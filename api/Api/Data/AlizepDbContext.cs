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
    public DbSet<ValuationBatch> ValuationBatches => Set<ValuationBatch>();
    public DbSet<CorrectionJob> CorrectionJobs => Set<CorrectionJob>();
    internal IQueryable<JournalValuation> PublishedValuations =>
        JournalValuations.FromSqlRaw("""SELECT * FROM "PublishedValuations" """).AsNoTracking();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<DailyMovementReport> DailyMovementReports => Set<DailyMovementReport>();
    public DbSet<DailyMovementRow> DailyMovementRows => Set<DailyMovementRow>();
    public DbSet<WalletCheckpoint> WalletCheckpoints => Set<WalletCheckpoint>();
    public DbSet<ReportJob> ReportJobs => Set<ReportJob>();
    public DbSet<ReportSubtotal> ReportSubtotals => Set<ReportSubtotal>();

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
        model.Entity<ReportJob>(entity =>
        {
            entity.ToTable("ReportJobs", table => table.HasCheckConstraint("CK_ReportJobs_State", """
                "State" IN ('queued','running','failed','completed') AND "Attempts" >= 0 AND "Chunk" >= 0
                AND "Dispatch" >= 0 AND "SourceRevision" >= 0
                AND ("LastInstant" IS NULL) = ("LastJournal" IS NULL)
                AND ("State" = 'completed') = ("PublicationId" IS NOT NULL)
                """.ReplaceLineEndings("\n")));
            entity.HasKey(x => new { x.OrganisationId, x.Id });
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DailyMovementReport>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.PublicationId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.DueAt, x.Id }).HasFilter("\"State\" IN ('queued','running')");
            entity.HasIndex(x => new { x.Id, x.OrganisationId }).HasFilter("\"CleanupPending\"");
            entity.HasIndex(x => new { x.OrganisationId, x.Date, x.SourceRevision }).IsUnique();
            entity.Property(x => x.Actor).HasMaxLength(256);
            entity.Property(x => x.State).HasMaxLength(16);
            entity.Property(x => x.Failure).HasMaxLength(64);
        });
        model.Entity<ReportSubtotal>(entity =>
        {
            entity.HasKey(x => new { x.OrganisationId, x.JobId, x.AccountId });
            entity.HasOne<ReportJob>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.JobId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.AccountId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.NativeDebit).HasPrecision(28, 2);
            entity.Property(x => x.NativeCredit).HasPrecision(28, 2);
            entity.Property(x => x.BookDebit).HasPrecision(28, 2);
            entity.Property(x => x.BookCredit).HasPrecision(28, 2);
        });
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
