using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class StagedRatePreview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CorrectionJobs_State",
                table: "CorrectionJobs");

            migrationBuilder.AddColumn<Guid>(
                name: "ProposedRateId",
                table: "JournalEntries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_OrganisationId_ProposedRateId",
                table: "JournalEntries",
                columns: new[] { "OrganisationId", "ProposedRateId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalEntries_Quote",
                table: "JournalEntries",
                sql: "\"ProposedRateId\" IS NULL OR \"RatePointId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CorrectionJobs_State",
                table: "CorrectionJobs",
                sql: "\"State\" IN ('queued','running','failed','completed','preview') AND \"Attempts\" >= 0 AND \"Chunk\" >= 0 AND \"Dispatch\" >= 0 AND \"Evaluated\" >= 0");

            migrationBuilder.AddForeignKey(
                name: "FK_JournalEntries_ValuationBatches_OrganisationId_ProposedRate~",
                table: "JournalEntries",
                columns: new[] { "OrganisationId", "ProposedRateId" },
                principalTable: "ValuationBatches",
                principalColumns: new[] { "OrganisationId", "Id" },
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                CREATE INDEX "IX_CorrectionJobs_Preview" ON "CorrectionJobs" ("Id") WHERE "State" = 'preview';
                CREATE FUNCTION alizep_guard_proposed_quote() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."ProposedRateId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM "JournalValuations" v WHERE v."OrganisationId" = NEW."OrganisationId"
                        AND v."Id" = NEW."ValuationId" AND v."BatchId" = NEW."ProposedRateId"
                    ) THEN RAISE EXCEPTION 'Proposed quote must belong to the staging batch'; END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER "GuardProposedQuote" BEFORE INSERT OR UPDATE ON "JournalEntries"
                    FOR EACH ROW EXECUTE FUNCTION alizep_guard_proposed_quote();
                CREATE FUNCTION alizep_verify_published_quote() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "JournalEntries" WHERE "OrganisationId" = NEW."OrganisationId"
                        AND "ProposedRateId" = NEW."Id") AND NOT EXISTS (
                        SELECT 1 FROM "RatePoints" WHERE "OrganisationId" = NEW."OrganisationId" AND "Id" = NEW."Id"
                        AND "Revision" = NEW."PublishedRevision" AND "Rate" IS NOT NULL
                    ) THEN RAISE EXCEPTION 'Missing published rate for staged valuations'; END IF;
                    RETURN NULL;
                END;
                $$;
                CREATE CONSTRAINT TRIGGER "VerifyPublishedQuote" AFTER UPDATE ON "ValuationBatches"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW."PublishedRevision" IS NOT NULL)
                    EXECUTE FUNCTION alizep_verify_published_quote();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "CorrectionJobs", "JournalEntries" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "JournalEntries" WHERE "ProposedRateId" IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM "CorrectionJobs" WHERE "Progress"->>'schedule' IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot discard staged rate history';
                    END IF;
                END;
                $$;
                DROP TRIGGER "VerifyPublishedQuote" ON "ValuationBatches";
                DROP FUNCTION alizep_verify_published_quote();
                DROP TRIGGER "GuardProposedQuote" ON "JournalEntries";
                DROP FUNCTION alizep_guard_proposed_quote();
                DROP INDEX "IX_CorrectionJobs_Preview";
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_JournalEntries_ValuationBatches_OrganisationId_ProposedRate~",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_OrganisationId_ProposedRateId",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalEntries_Quote",
                table: "JournalEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CorrectionJobs_State",
                table: "CorrectionJobs");

            migrationBuilder.DropColumn(
                name: "ProposedRateId",
                table: "JournalEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CorrectionJobs_State",
                table: "CorrectionJobs",
                sql: "\"State\" IN ('queued','running','failed','completed') AND \"Attempts\" >= 0 AND \"Chunk\" >= 0 AND \"Dispatch\" >= 0 AND \"Evaluated\" >= 0");
        }
    }
}
