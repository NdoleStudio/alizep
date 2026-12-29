using Api.Ledger;
using Api.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed class AlizepDbContext(DbContextOptions<AlizepDbContext> options)
    : DbContext(options)
{
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ClerkDeletion> ClerkDeletions => Set<ClerkDeletion>();
    public DbSet<WebhookReceipt> WebhookReceipts => Set<WebhookReceipt>();
    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();
    public DbSet<LedgerRevision> LedgerRevisions => Set<LedgerRevision>();
    public DbSet<LedgerReceipt> LedgerReceipts => Set<LedgerReceipt>();
    public DbSet<RatePoint> RatePoints => Set<RatePoint>();
    public DbSet<JournalGroup> JournalGroups => Set<JournalGroup>();
    public DbSet<LedgerJournal> Journals => Set<LedgerJournal>();
    public DbSet<JournalVersion> JournalVersions => Set<JournalVersion>();
    public DbSet<JournalValuation> JournalValuations => Set<JournalValuation>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<DailyMovementReport> DailyMovementReports => Set<DailyMovementReport>();
    public DbSet<DailyMovementRow> DailyMovementRows => Set<DailyMovementRow>();
    public DbSet<WalletCheckpoint> WalletCheckpoints => Set<WalletCheckpoint>();

    internal async Task SaveStandaloneAsync(CancellationToken ct)
    {
        try
        {
            await SaveChangesAsync(ct);
        }
        finally
        {
            // Failed or cancelled standalone commands must not be flushed by another command in this scope.
            ChangeTracker.Clear();
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        LedgerModel.Configure(model);
        JournalModel.Configure(model);
        DailyMovementModel.Configure(model);
        model.Entity<WalletCheckpoint>(entity =>
        {
            entity.ToTable("WalletCheckpoints", table => table.HasCheckConstraint("CK_WalletCheckpoints_Position", """
                "Native" <> 'NaN'::numeric AND "Book" <> 'NaN'::numeric AND ("Book" = 0 OR sign("Native") = sign("Book"))
                """));
            entity.HasKey(x => new { x.OrganisationId, x.AccountId, x.Revision });
            entity.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.AccountId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.Revision })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganisationId, x.AccountId, x.Through, x.Revision });
            entity.Property(x => x.Native).HasPrecision(22, 2);
            entity.Property(x => x.Book).HasPrecision(22, 2);
        });
        model.Entity<Organisation>(entity =>
        {
            entity.ToTable("Organisations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnType("uuid").ValueGeneratedNever();
            entity.Property(x => x.ClerkOrganisationId).HasMaxLength(128).IsRequired();
            entity.Property(x => x.BaseCurrency).HasMaxLength(3).IsRequired();
            entity.Property(x => x.TimeZone).HasMaxLength(128).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(x => x.DisabledAt).HasColumnType("timestamp with time zone");
            entity.HasIndex(x => x.ClerkOrganisationId).IsUnique()
                .HasDatabaseName("UX_Organisations_ClerkOrganisationId");
        });

        model.Entity<ApiKey>(entity =>
        {
            entity.ToTable("ApiKeys", table =>
                table.HasCheckConstraint("CK_ApiKeys_SecretHashLength", """octet_length("SecretHash") = 32"""));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnType("uuid").ValueGeneratedNever();
            entity.Property(x => x.OrganisationId).HasColumnType("uuid").IsRequired();
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.Property(x => x.SecretHash).HasColumnType("bytea").IsRequired();
            entity.Property(x => x.Scopes).HasColumnType("text[]").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone").IsRequired();
            entity.Property(x => x.CreatedBy).HasMaxLength(256).IsRequired();
            entity.Property(x => x.RevokedAt).HasColumnType("timestamp with time zone");
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganisationId, x.CreatedAt });
        });

        model.Entity<AuditEvent>(entity =>
        {
            entity.ToTable("AuditEvents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnType("uuid").ValueGeneratedNever();
            entity.Property(x => x.OrganisationId).HasColumnType("uuid").IsRequired();
            entity.Property(x => x.ActorId).HasMaxLength(256).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(100).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(256).IsRequired();
            entity.Property(x => x.RecordedAt).HasColumnType("timestamp with time zone").IsRequired();
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganisationId, x.RecordedAt });
        });

        model.Entity<ClerkDeletion>(entity =>
        {
            entity.ToTable("ClerkDeletions");
            entity.HasKey(x => x.ClerkOrganisationId);
            entity.Property(x => x.ClerkOrganisationId).HasMaxLength(128).ValueGeneratedNever().IsRequired();
            entity.Property(x => x.RecordedAt).HasColumnType("timestamp with time zone").IsRequired();
        });

        model.Entity<WebhookReceipt>(entity =>
        {
            entity.ToTable("WebhookReceipts");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(256).ValueGeneratedNever().IsRequired();
            entity.Property(x => x.EventType).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ProcessedAt).HasColumnType("timestamp with time zone").IsRequired();
        });
    }
}
