using Microsoft.EntityFrameworkCore;

namespace Api.Ledger;

internal static class JournalModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<JournalGroup>(e =>
        {
            e.ToTable("JournalGroups");
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.Revision })
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Reference).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(512);
            e.Property(x => x.Source).HasMaxLength(128);
            e.Property(x => x.ExternalId).HasMaxLength(128);
            e.HasIndex(x => new { x.OrganisationId, x.Reference, x.Id });
            e.HasIndex(x => new { x.OrganisationId, x.Source, x.ExternalId }).IsUnique();
        });
        model.Entity<LedgerJournal>(e =>
        {
            e.ToTable("Journals");
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<JournalGroup>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.GroupId })
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Source).HasMaxLength(128);
            e.Property(x => x.ExternalId).HasMaxLength(128);
            e.HasIndex(x => new { x.OrganisationId, x.Sequence }).IsUnique();
            e.HasIndex(x => new { x.OrganisationId, x.Source, x.ExternalId }).IsUnique();
        });
        model.Entity<JournalVersion>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(512);
            e.HasAlternateKey(x => new { x.OrganisationId, x.JournalId, x.Id });
            e.HasOne<JournalVersion>().WithMany()
                .HasForeignKey(x => new { x.OrganisationId, x.JournalId, x.SupersedesId })
                .HasPrincipalKey(x => new { x.OrganisationId, x.JournalId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.SupersedesId }).IsUnique();
            e.ToTable("JournalVersions", t => t.HasCheckConstraint("CK_JournalVersions_Refund", """
                ("RefundOf" IS NULL AND "RefundAmount" IS NULL AND "FeeIndex" IS NULL
                    AND "Kind" NOT IN ('customerRefund', 'providerRefund', 'feeRecovery'))
                OR ("RefundOf" IS NOT NULL AND "RefundOf" <> "JournalId" AND "RefundAmount" IS NOT NULL
                    AND "RefundAmount" > 0 AND "RefundAmount" <> 'NaN'::numeric
                    AND (("Kind" IN ('customerRefund', 'providerRefund') AND "FeeIndex" IS NULL)
                        OR ("Kind" = 'feeRecovery' AND "FeeIndex" IS NOT NULL AND "FeeIndex" BETWEEN 0 AND 15)))
                """.ReplaceLineEndings("\n")));
            e.HasOne<LedgerJournal>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.RefundOf })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.RefundOf, x.FeeIndex });
            e.Property(x => x.RefundAmount).HasPrecision(22, 2);
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<LedgerJournal>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.JournalId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.Revision })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.JournalId, x.Revision }).IsUnique();
            e.HasIndex(x => new { x.OrganisationId, x.EffectiveAt, x.JournalId });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Facts).HasColumnType("jsonb");
        });
        model.Entity<CorrectionJob>(e =>
        {
            e.ToTable("CorrectionJobs", t => t.HasCheckConstraint("CK_CorrectionJobs_State",
                "\"State\" IN ('queued','running','failed','completed','preview') AND \"Attempts\" >= 0 AND \"Chunk\" >= 0 AND \"Dispatch\" >= 0 AND \"Evaluated\" >= 0"));
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<ValuationBatch>().WithOne().HasForeignKey<CorrectionJob>(x => new { x.OrganisationId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.DueAt, x.Id }).HasFilter("\"State\" IN ('queued','running')");
            e.Property(x => x.Progress).HasColumnType("jsonb");
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Actor).HasMaxLength(256);
            e.Property(x => x.Failure).HasMaxLength(64);
        });
        model.Entity<ValuationBatch>(e =>
        {
            e.ToTable("ValuationBatches", t => t.HasCheckConstraint("CK_ValuationBatches_Revision",
                "\"PublishedRevision\" IS NULL OR \"PublishedRevision\" = \"SourceRevision\" + 1"));
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.SourceRevision })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.PublishedRevision })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.PublishedRevision }).IsUnique();
        });
        model.Entity<JournalValuation>(e =>
        {
            e.ToTable("JournalValuations", t => t.HasCheckConstraint("CK_JournalValuations_Publication",
                "(\"Revision\" IS NULL) <> (\"BatchId\" IS NULL)"));
            e.HasKey(x => new { x.OrganisationId, x.Id });
            e.HasOne<ValuationBatch>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.BatchId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.BatchId, x.VersionId }).IsUnique().HasFilter("\"BatchId\" IS NOT NULL");
            e.HasOne<JournalVersion>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.VersionId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.Revision })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganisationId, x.VersionId, x.Revision }).IsUnique();
        });
        model.Entity<JournalEntry>(e =>
        {
            e.ToTable("JournalEntries", t => t.HasCheckConstraint("CK_JournalEntries_Amounts", """
                "Ordinal" > 0 AND "Native" <> 'NaN'::numeric AND "Book" <> 'NaN'::numeric AND "Economic" <> 'NaN'::numeric
                AND ("Native" <> 0 OR "Book" <> 0 OR "Economic" <> 0)
                """.ReplaceLineEndings("\n")));
            e.HasKey(x => new { x.OrganisationId, x.ValuationId, x.Ordinal });
            e.HasOne<JournalValuation>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.ValuationId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.AccountId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<RatePoint>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.RatePointId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ValuationBatch>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.ProposedRateId })
                .OnDelete(DeleteBehavior.Restrict);
            e.ToTable("JournalEntries", t => t.HasCheckConstraint("CK_JournalEntries_Quote",
                "\"ProposedRateId\" IS NULL OR \"RatePointId\" IS NULL"));
            e.HasIndex(x => new { x.OrganisationId, x.AccountId, x.ValuationId });
            e.Property(x => x.Native).HasPrecision(22, 2);
            e.Property(x => x.Book).HasPrecision(22, 2);
            e.Property(x => x.Economic).HasPrecision(22, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.StatementReference).HasMaxLength(128);
        });
    }
}
