using Api.Data;
using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Reporting;

public sealed class DailyMovementReport
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required DateOnly Date { get; init; }
    public required long SourceRevision { get; init; }
    public required DateTimeOffset? SourceRecordedAt { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }
    public required string TimeZone { get; init; }
    public required string BaseCurrency { get; init; }
}

public sealed class DailyMovementRow
{
    public required Guid OrganisationId { get; init; }
    public required Guid ReportId { get; init; }
    public required Guid AccountId { get; init; }
    public required string Currency { get; init; }
    public required decimal NativeDebit { get; init; }
    public required decimal NativeCredit { get; init; }
    public required decimal BookDebit { get; init; }
    public required decimal BookCredit { get; init; }
}

internal static class DailyMovementModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<DailyMovementReport>(entity =>
        {
            entity.ToTable("DailyMovementReports", table => table.HasCheckConstraint("CK_DailyMovementReports_Source",
                """
                ("SourceRevision" = 0 AND "SourceRecordedAt" IS NULL)
                OR ("SourceRevision" > 0 AND "SourceRecordedAt" IS NOT NULL)
                """.ReplaceLineEndings("\n")));
            entity.HasKey(x => new { x.OrganisationId, x.Id });
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganisationId, x.Date, x.SourceRevision }).IsUnique();
            entity.Property(x => x.BaseCurrency).HasMaxLength(3);
            entity.Property(x => x.TimeZone).HasMaxLength(128);
        });
        model.Entity<DailyMovementRow>(entity =>
        {
            entity.ToTable("DailyMovementRows", table => table.HasCheckConstraint("CK_DailyMovementRows_Amounts",
                """
                "NativeDebit" >= 0 AND "NativeDebit" <> 'NaN'::numeric
                AND "NativeCredit" >= 0 AND "NativeCredit" <> 'NaN'::numeric
                AND "BookDebit" >= 0 AND "BookDebit" <> 'NaN'::numeric
                AND "BookCredit" >= 0 AND "BookCredit" <> 'NaN'::numeric
                """.ReplaceLineEndings("\n")));
            entity.HasKey(x => new { x.OrganisationId, x.ReportId, x.AccountId });
            entity.HasOne<DailyMovementReport>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.ReportId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.AccountId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.NativeDebit).HasPrecision(28, 2);
            entity.Property(x => x.NativeCredit).HasPrecision(28, 2);
            entity.Property(x => x.BookDebit).HasPrecision(28, 2);
            entity.Property(x => x.BookCredit).HasPrecision(28, 2);
        });
    }
}
