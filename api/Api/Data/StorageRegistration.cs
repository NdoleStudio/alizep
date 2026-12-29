using Api.Ledger;
using Api.Reporting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Data;

internal static class StorageRegistration
{
    public static IServiceCollection AddStorage(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = configuration["Storage:Provider"] ?? "Postgres";
        if (!string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unsupported Storage:Provider. Register the provider before selecting it.");
        services.AddDbContext<AlizepDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.")));
        services.AddScoped<IOrganisationRepository, PostgresOrganisationRepository>();
        services.AddScoped<IApiKeyRepository, PostgresApiKeyRepository>();
        services.AddScoped<ILedgerStore, PostgresLedgerStore>();
        services.AddScoped<IAccountRepository, PostgresAccountRepository>();
        services.AddScoped<IRateRepository, PostgresRateRepository>();
        services.AddScoped<IJournalRepository, PostgresJournalRepository>();
        services.AddScoped<IReplayRepository, PostgresReplayRepository>();
        services.AddScoped<ICorrectionJobRepository, PostgresCorrectionJobRepository>();
        services.AddScoped<ICorrectionWorker, CorrectionWorker>();
        services.AddScoped<IPostingRepository, PostgresPostingRepository>();
        services.AddScoped<IDailyMovementRepository, PostgresDailyMovementRepository>();
        services.AddScoped<IReportJobRepository, PostgresReportJobRepository>();
        services.AddScoped<IStatementRepository, PostgresStatementRepository>();
        services.AddScoped<IStorageHealth, PostgresHealth>();
        services.AddSingleton<IStorageErrors, PostgresErrors>();
        return services;
    }
}

public interface IStorageErrors
{
    bool IsUnavailable(Exception exception);
}

internal sealed class PostgresErrors : IStorageErrors
{
    public bool IsUnavailable(Exception exception) => exception switch
    {
        NpgsqlException { IsTransient: true } => true,
        DbUpdateException or InvalidOperationException when exception.InnerException is not null =>
            IsUnavailable(exception.InnerException),
        _ => false
    };
}

internal interface IStorageHealth
{
    Task<bool> ReadyAsync(CancellationToken ct);
}

internal sealed class PostgresHealth(IConfiguration configuration, IServiceProvider services, ILogger<PostgresHealth> logger)
    : IStorageHealth
{
    public Task<bool> ReadyAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Postgres")))
            return services.GetRequiredService<AlizepDbContext>().Database.CanConnectAsync(ct);
        logger.LogError("Readiness unavailable because ConnectionStrings:Postgres is not configured.");
        return Task.FromResult(false);
    }
}
