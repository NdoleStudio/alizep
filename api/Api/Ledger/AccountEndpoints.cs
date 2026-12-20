using System.Globalization;
using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

public sealed record CreateAccountRequest(string Code, string Name, string Kind, string Classification,
    Guid? ParentId = null, string? Currency = null, string? Role = null);

public sealed record AccountResponse(Guid Id, string Code, string Name, string Kind, string Classification,
    Guid? ParentId, string? Currency, string? Role, bool Archived, string? Native, string? Book, long Revision);

public sealed record AccountPage(long Revision, AccountResponse[] Items, Guid? Next);

internal static class AccountEndpoints
{
    private static readonly (string Code, string Name, string Classification, string Role)[] SystemAccounts =
    [
        ("SYS-OPENING", "Opening equity", "equity", "openingEquity"),
        ("SYS-FX-GAIN", "Realised FX gain", "income", "realisedFxGain"),
        ("SYS-FX-LOSS", "Realised FX loss", "expense", "realisedFxLoss"),
        ("SYS-ROUNDING", "Rounding", "expense", "rounding")
    ];

    public static void MapAccountEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/accounts").WithTags("Accounts");
        Describe<AccountPage>(group.MapGet("", ListAsync), "ListAccounts", AuthConstants.FinancialRead);
        Describe<AccountResponse>(group.MapGet("/{id:guid}", FindAsync), "GetAccount", AuthConstants.FinancialRead);
        Describe<AccountResponse>(group.MapPost("", CreateAsync), "CreateAccount", AuthConstants.ClerkAdmin, 201);
        foreach (var archive in new[] { true, false })
        {
            var path = archive ? "/archive" : "/restore";
            var endpoint = group.MapPost("/{id:guid}" + path, (Guid organisationId, Guid id, ClaimsPrincipal user,
                [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger,
                AlizepDbContext db, CancellationToken ct) =>
                ledger.WriteAsync(organisationId, user, key, archive ? "account.archived" : "account.restored", id,
                    cmd => SetArchivedAsync(db, cmd, id, archive, ct), ct));
            Describe<AccountResponse>(endpoint, archive ? "ArchiveAccount" : "RestoreAccount", AuthConstants.ClerkAdmin);
        }
    }

    private static Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct, Guid? after = null, long? revision = null, int limit = 50) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (after.HasValue && !revision.HasValue)
                return Invalid("revision", "Supply the revision returned by the first page.");
            if (revision.HasValue && current != revision)
                return Stale();
            var query = db.LedgerAccounts.AsNoTracking().Where(x => x.OrganisationId == organisationId);
            if (after is { } cursor)
            {
                if (!await query.AnyAsync(x => x.Id == cursor, ct))
                    return Invalid("after", "Use a cursor from this account list.");
                query = query.Where(x => x.Id.CompareTo(cursor) > 0);
            }
            var rows = await query.OrderBy(x => x.Id).Take(limit + 1).ToListAsync(ct);
            return Results.Ok(new AccountPage(current, rows.Take(limit).Select(x => Response(x, current)).ToArray(),
                rows.Count > limit ? rows[limit - 1].Id : null));
        }, ct);

    private static Task<IResult> FindAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, AlizepDbContext db, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, revision) =>
        {
            var account = await db.LedgerAccounts.FindAsync([organisationId, id], ct);
            return account is null ? Results.NotFound() : Results.Ok(Response(account, revision));
        }, ct);

    private static Task<IResult> CreateAsync(Guid organisationId, ClaimsPrincipal user, CreateAccountRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, AlizepDbContext db,
        CancellationToken ct)
    {
        var input = request with { Code = request.Code?.Trim().ToUpperInvariant() ?? "", Name = request.Name?.Trim() ?? "" };
        return ledger.WriteAsync(organisationId, user, key, "account.created", input,
            cmd => CreateAccountAsync(db, cmd, input, ct), ct);
    }

    private static async Task<IResult> CreateAccountAsync(AlizepDbContext db, LedgerCommand cmd,
        CreateAccountRequest input, CancellationToken ct)
    {
        var org = cmd.Organisation;
        if (input.Code.Length is < 1 or > 64 || input.Code.StartsWith("SYS-", StringComparison.Ordinal)
            || input.Code.Any(char.IsControl))
            return Invalid("code", "Use a code up to 64 characters outside the reserved SYS- prefix.");
        if (input.Name.Length is < 1 or > 128 || input.Name.Any(char.IsControl))
            return Invalid("name", "Use a name from 1 to 128 characters.");
        if (input.Classification is not ("asset" or "liability" or "equity" or "income" or "expense"))
            return Invalid("classification", "Use asset, liability, equity, income or expense.");
        if (input.Kind is not ("wallet" or "category" or "group"))
            return Invalid("kind", "Use wallet, category or group.");
        if (input.Kind == "wallet" && input.Classification != "asset")
            return Invalid("classification", "Wallet accounts are assets with a signed balance.");
        if (input.Kind == "wallet" && !Supported(input.Currency)
            || input.Kind == "group" && input.Currency is not null
            || input.Kind == "category" && input.Currency is not null && input.Currency != org.BaseCurrency)
            return Invalid("currency", "Specify a supported wallet currency, base currency for categories, or none for groups.");
        if (input.Role is not null && (input.Kind != "category" || (input.Classification, input.Role) is not
            (("income", "sales") or ("expense", "costOfGoods" or "processorFee" or "fulfilmentFee"))))
            return Invalid("role", "Use a supported role for the category classification.");

        if (input.ParentId is { } parentId)
        {
            var parent = await db.LedgerAccounts.FindAsync([org.Id, parentId], ct);
            if (parent is null)
                return Results.NotFound();
            if (parent.Archived)
                return Conflict("parent_archived", "Restore the parent first.");
            if (parent.Kind != "group" || parent.Classification != input.Classification)
                return Invalid("parentId", "The parent must be a group of the same classification.");
        }
        var chart = db.LedgerAccounts.Where(x => x.OrganisationId == org.Id);
        if (await chart.AnyAsync(x => x.Code == input.Code, ct))
            return Conflict("account_code_exists", "Account code already in use.");
        var account = new LedgerAccount
        {
            OrganisationId = org.Id, Code = input.Code, Name = input.Name, Kind = input.Kind,
            Classification = input.Classification, Role = input.Role, ParentId = input.ParentId,
            Currency = input.Kind == "category" ? org.BaseCurrency : input.Currency
        };
        if (input.Kind == "wallet")
            account.SetPosition(default);
        var created = new List<LedgerAccount> { account };
        if (!await chart.AnyAsync(ct))
            created.AddRange(SystemAccounts.Select(system => new LedgerAccount
            {
                OrganisationId = org.Id, Code = system.Code, Name = system.Name, Kind = "category",
                Classification = system.Classification, Role = system.Role, Currency = org.BaseCurrency
            }));
        db.LedgerAccounts.AddRange(created);
        return cmd.Accept(account.Id, Response(account, cmd.Revision + 1), 201,
            created.Select(x => x.Id).ToArray(), location: $"/v1/organisations/{org.Id}/accounts/{account.Id}");
    }

    private static async Task<IResult> SetArchivedAsync(AlizepDbContext db, LedgerCommand cmd,
        Guid id, bool archive, CancellationToken ct)
    {
        var orgId = cmd.Organisation.Id;
        var account = await db.LedgerAccounts.FindAsync([orgId, id], ct);
        if (account is null)
            return Results.NotFound();
        if (account.Archived == archive)
            return Conflict("account_state_conflict", "The account is already in that state.");
        if (archive && (SystemAccounts.Any(x => x.Role == account.Role)
            || account.Native.GetValueOrDefault() != 0 || account.Book.GetValueOrDefault() != 0
            || await db.LedgerAccounts.AnyAsync(x => x.OrganisationId == orgId && x.ParentId == id && !x.Archived, ct)))
            return Conflict("account_in_use", "System accounts, nonempty wallets and groups with active children cannot be archived.");
        if (!archive && account.ParentId is { } parent &&
            !await db.LedgerAccounts.AnyAsync(x => x.OrganisationId == orgId && x.Id == parent && !x.Archived, ct))
            return Conflict("parent_archived", "Restore the parent first.");
        account.Archived = archive;
        return cmd.Accept(id, Response(account, cmd.Revision + 1), changedIds: [id]);
    }

    private static AccountResponse Response(LedgerAccount x, long revision) =>
        new(x.Id, x.Code, x.Name, x.Kind, x.Classification, x.ParentId, x.Currency, x.Role, x.Archived,
            x.Native?.ToString("F2", CultureInfo.InvariantCulture), x.Book?.ToString("F2", CultureInfo.InvariantCulture),
            revision);
}
