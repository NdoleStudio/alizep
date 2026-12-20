using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Ledger;

internal static class LedgerModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<LedgerAccount>(entity =>
        {
            entity.ToTable("LedgerAccounts", table =>
            {
                table.HasCheckConstraint("CK_LedgerAccounts_Parent", """
                    "ParentId" IS NULL OR "ParentId" <> "Id"
                    """);
                table.HasCheckConstraint("CK_LedgerAccounts_Classification", """
                    "Classification" IN ('asset', 'liability', 'equity', 'income', 'expense')
                    """);
                table.HasCheckConstraint("CK_LedgerAccounts_Currency", """
                    "Currency" IS NULL OR "Currency" IN ('XAF', 'NGN', 'USD', 'EUR')
                    """);
                table.HasCheckConstraint("CK_LedgerAccounts_Position", """
                    ("Kind" = 'wallet' AND "Classification" = 'asset' AND "Currency" IS NOT NULL
                        AND "Native" IS NOT NULL AND "Book" IS NOT NULL
                        AND "Native" <> 'NaN'::numeric AND "Book" <> 'NaN'::numeric
                        AND ("Book" = 0 OR sign("Book") = sign("Native"))
                        AND (NOT "Archived" OR ("Native" = 0 AND "Book" = 0)))
                    OR ("Kind" IN ('group', 'category') AND "Native" IS NULL AND "Book" IS NULL
                        AND ("Kind" = 'group') = ("Currency" IS NULL))
                    """.ReplaceLineEndings("\n"));
            });
            entity.HasKey(x => new { x.OrganisationId, x.Id });
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.ParentId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Code).HasMaxLength(64);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.Property(x => x.Kind).HasMaxLength(16);
            entity.Property(x => x.Classification).HasMaxLength(16);
            entity.Property(x => x.Role).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Native).HasPrecision(22, 2);
            entity.Property(x => x.Book).HasPrecision(22, 2);
            entity.HasIndex(x => new { x.OrganisationId, x.Code }).IsUnique();
        });

        model.Entity<LedgerRevision>(entity =>
        {
            entity.ToTable("LedgerRevisions", table =>
                table.HasCheckConstraint("CK_LedgerRevisions_Number", "\"Number\" > 0"));
            entity.HasKey(x => new { x.OrganisationId, x.Number });
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.ActorId).HasMaxLength(256);
            entity.Property(x => x.Operation).HasMaxLength(100);
        });

        model.Entity<LedgerReceipt>(entity =>
        {
            entity.ToTable("LedgerReceipts");
            entity.HasKey(x => new { x.OrganisationId, x.Caller, x.Key });
            entity.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Caller).HasMaxLength(256);
            entity.Property(x => x.Operation).HasMaxLength(100);
        });

        model.Entity<RatePoint>(entity =>
        {
            entity.ToTable("RatePoints", table =>
            {
                table.HasCheckConstraint("CK_RatePoints_Rate", """
                    ("Rate" IS NULL AND "PreviousId" IS NOT NULL)
                    OR ("Rate" IS NOT NULL AND "Rate" > 0 AND "Rate" <> 'NaN'::numeric)
                    """.ReplaceLineEndings("\n"));
                table.HasCheckConstraint("CK_RatePoints_Previous", """
                    "PreviousId" IS NULL OR "PreviousId" <> "Id"
                    """);
                table.HasCheckConstraint("CK_RatePoints_Currency", """
                    "Currency" IN ('XAF', 'NGN', 'USD', 'EUR')
                    """);
            });
            entity.HasKey(x => new { x.OrganisationId, x.Id });
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Rate).HasPrecision(24, 12);
            entity.HasOne<LedgerRevision>().WithMany().HasForeignKey(x => new { x.OrganisationId, x.Revision })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RatePoint>().WithMany()
                .HasPrincipalKey(x => new { x.OrganisationId, x.Currency, x.EffectiveFrom, x.Id })
                .HasForeignKey(x => new { x.OrganisationId, x.Currency, x.EffectiveFrom, x.PreviousId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganisationId, x.Currency, x.EffectiveFrom })
                .HasFilter("\"PreviousId\" IS NULL").IsUnique();
            entity.HasIndex(x => new { x.OrganisationId, x.PreviousId }).IsUnique();
            entity.HasIndex(x => new { x.OrganisationId, x.Currency, x.EffectiveFrom, x.Revision }).IsUnique();
        });
    }
}
