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
            e.ToTable("JournalVersions");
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
        model.Entity<JournalValuation>(e =>
        {
            e.ToTable("JournalValuations");
            e.HasKey(x => new { x.OrganisationId, x.Id });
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
            e.HasIndex(x => new { x.OrganisationId, x.AccountId, x.ValuationId });
            e.Property(x => x.Native).HasPrecision(22, 2);
            e.Property(x => x.Book).HasPrecision(22, 2);
            e.Property(x => x.Economic).HasPrecision(22, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.StatementReference).HasMaxLength(128);
        });
    }
}
