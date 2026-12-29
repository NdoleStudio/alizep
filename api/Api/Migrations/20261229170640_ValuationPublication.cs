using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class ValuationPublication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<long>(
                name: "Revision",
                table: "JournalValuations",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AddColumn<Guid>(
                name: "BatchId",
                table: "JournalValuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ValuationBatches",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRevision = table.Column<long>(type: "bigint", nullable: false),
                    PublishedRevision = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ValuationBatches", x => new { x.OrganisationId, x.Id });
                    table.CheckConstraint("CK_ValuationBatches_Revision", "\"PublishedRevision\" IS NULL OR \"PublishedRevision\" = \"SourceRevision\" + 1");
                    table.ForeignKey(
                        name: "FK_ValuationBatches_LedgerRevisions_OrganisationId_PublishedRe~",
                        columns: x => new { x.OrganisationId, x.PublishedRevision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ValuationBatches_LedgerRevisions_OrganisationId_SourceRevis~",
                        columns: x => new { x.OrganisationId, x.SourceRevision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JournalValuations_OrganisationId_BatchId_VersionId",
                table: "JournalValuations",
                columns: new[] { "OrganisationId", "BatchId", "VersionId" },
                unique: true,
                filter: "\"BatchId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalValuations_Publication",
                table: "JournalValuations",
                sql: "(\"Revision\" IS NULL) <> (\"BatchId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ValuationBatches_OrganisationId_PublishedRevision",
                table: "ValuationBatches",
                columns: new[] { "OrganisationId", "PublishedRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ValuationBatches_OrganisationId_SourceRevision",
                table: "ValuationBatches",
                columns: new[] { "OrganisationId", "SourceRevision" });

            migrationBuilder.AddForeignKey(
                name: "FK_JournalValuations_ValuationBatches_OrganisationId_BatchId",
                table: "JournalValuations",
                columns: new[] { "OrganisationId", "BatchId" },
                principalTable: "ValuationBatches",
                principalColumns: new[] { "OrganisationId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE VIEW "PublishedValuations" AS
                    SELECT v."OrganisationId", v."Id", v."VersionId",
                        coalesce(v."Revision", b."PublishedRevision") AS "Revision", v."PolicyVersion", v."BatchId"
                    FROM "JournalValuations" v
                    LEFT JOIN "ValuationBatches" b ON b."OrganisationId" = v."OrganisationId" AND b."Id" = v."BatchId"
                    WHERE v."Revision" IS NOT NULL OR b."PublishedRevision" IS NOT NULL;

                CREATE FUNCTION alizep_guard_batch() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        IF OLD."PublishedRevision" IS NOT NULL THEN
                            RAISE EXCEPTION 'Published valuation batches cannot be deleted';
                        END IF;
                        RETURN OLD;
                    END IF;
                    IF TG_OP = 'INSERT' THEN
                        IF NEW."PublishedRevision" IS NOT NULL THEN
                            RAISE EXCEPTION 'A valuation batch must start private';
                        END IF;
                    ELSIF OLD."PublishedRevision" IS NOT NULL
                       OR NEW."SourceRevision" <> OLD."SourceRevision"
                       OR NEW."OrganisationId" <> OLD."OrganisationId" OR NEW."Id" <> OLD."Id" THEN
                        RAISE EXCEPTION 'A valuation batch cannot be reassigned or republished';
                    ELSIF NEW."PublishedRevision" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM "LedgerRevisions" WHERE "OrganisationId" = NEW."OrganisationId"
                            AND "Number" = NEW."PublishedRevision" AND "Operation" = 'journals.replayed'
                    ) THEN
                        RAISE EXCEPTION 'Publication requires a dedicated replay revision';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER "GuardValuationBatch" BEFORE INSERT OR UPDATE OR DELETE ON "ValuationBatches"
                    FOR EACH ROW EXECUTE FUNCTION alizep_guard_batch();

                CREATE FUNCTION alizep_guard_replay_revision() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF (OLD."Operation" = 'journals.replayed' OR NEW."Operation" = 'journals.replayed')
                        AND (OLD."Operation", OLD."OrganisationId", OLD."Number") IS DISTINCT FROM
                            (NEW."Operation", NEW."OrganisationId", NEW."Number") THEN
                        RAISE EXCEPTION 'Replay revision identity is immutable';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER "GuardReplayRevision" BEFORE UPDATE OF "Operation", "OrganisationId", "Number"
                    ON "LedgerRevisions" FOR EACH ROW EXECUTE FUNCTION alizep_guard_replay_revision();

                CREATE FUNCTION alizep_require_replay_batch() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM "ValuationBatches"
                        WHERE "OrganisationId" = NEW."OrganisationId" AND "PublishedRevision" = NEW."Number") THEN
                        RAISE EXCEPTION 'A replay revision must publish its valuation batch in the same transaction';
                    END IF;
                    RETURN NULL;
                END;
                $$;
                CREATE CONSTRAINT TRIGGER "RequireReplayBatch" AFTER INSERT OR UPDATE ON "LedgerRevisions"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW."Operation" = 'journals.replayed')
                    EXECUTE FUNCTION alizep_require_replay_batch();

                CREATE FUNCTION alizep_guard_staged_valuation() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    source_revision bigint;
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        IF OLD."BatchId" IS NOT NULL AND EXISTS (SELECT 1 FROM "ValuationBatches"
                            WHERE "OrganisationId" = OLD."OrganisationId" AND "Id" = OLD."BatchId"
                            AND "PublishedRevision" IS NOT NULL FOR SHARE) THEN
                            RAISE EXCEPTION 'Published batch valuations are immutable';
                        END IF;
                        RETURN OLD;
                    END IF;
                    IF TG_OP = 'UPDATE' AND OLD IS NOT DISTINCT FROM NEW THEN RETURN NEW; END IF;
                    IF TG_OP = 'UPDATE' AND (OLD."BatchId" IS NOT NULL OR NEW."BatchId" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Staged valuation identity is immutable';
                    END IF;
                    IF NEW."BatchId" IS NOT NULL THEN
                        SELECT "SourceRevision" INTO source_revision FROM "ValuationBatches"
                        WHERE "OrganisationId" = NEW."OrganisationId" AND "Id" = NEW."BatchId"
                            AND "PublishedRevision" IS NULL FOR SHARE;
                        IF NOT FOUND OR NOT EXISTS (
                            SELECT 1 FROM "JournalVersions" WHERE "OrganisationId" = NEW."OrganisationId"
                                AND "Id" = NEW."VersionId" AND "Revision" <= source_revision
                        ) THEN
                            RAISE EXCEPTION 'Only existing versions can be staged in a private batch';
                        END IF;
                    ELSIF EXISTS (SELECT 1 FROM "LedgerRevisions" r JOIN "JournalVersions" v
                        ON v."OrganisationId" = r."OrganisationId" AND v."Id" = NEW."VersionId"
                        WHERE r."OrganisationId" = NEW."OrganisationId" AND r."Number" = NEW."Revision"
                            AND r."Operation" = 'journals.replayed' AND v."Revision" <> r."Number") THEN
                        RAISE EXCEPTION 'Replayed valuations of existing versions must use the batch';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER "GuardStagedValuation" BEFORE INSERT OR UPDATE OR DELETE
                    ON "JournalValuations" FOR EACH ROW EXECUTE FUNCTION alizep_guard_staged_valuation();

                CREATE FUNCTION alizep_guard_staged_entries() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE published bigint;
                BEGIN
                    IF TG_OP = 'UPDATE' AND (OLD."OrganisationId", OLD."ValuationId") <> (NEW."OrganisationId", NEW."ValuationId") THEN
                        RAISE EXCEPTION 'Entries cannot move between valuations';
                    END IF;
                    SELECT b."PublishedRevision" INTO published FROM "JournalValuations" v
                    JOIN "ValuationBatches" b ON b."OrganisationId" = v."OrganisationId" AND b."Id" = v."BatchId"
                    WHERE v."OrganisationId" = coalesce(NEW."OrganisationId", OLD."OrganisationId")
                        AND v."Id" = coalesce(NEW."ValuationId", OLD."ValuationId") FOR SHARE OF b;
                    IF published IS NOT NULL THEN RAISE EXCEPTION 'Published batch entries are immutable'; END IF;
                    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER "GuardStagedEntries" BEFORE INSERT OR UPDATE OR DELETE
                    ON "JournalEntries" FOR EACH ROW EXECUTE FUNCTION alizep_guard_staged_entries();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "ValuationBatches", "JournalValuations" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "ValuationBatches") THEN
                        RAISE EXCEPTION 'Cannot downgrade a ledger containing valuation batches';
                    END IF;
                END;
                $$;
                DROP VIEW "PublishedValuations";
                DROP TRIGGER "GuardStagedEntries" ON "JournalEntries";
                DROP FUNCTION alizep_guard_staged_entries();
                DROP TRIGGER "RequireReplayBatch" ON "LedgerRevisions";
                DROP FUNCTION alizep_require_replay_batch();
                DROP TRIGGER "GuardReplayRevision" ON "LedgerRevisions";
                DROP FUNCTION alizep_guard_replay_revision();
                DROP TRIGGER "GuardStagedValuation" ON "JournalValuations";
                DROP FUNCTION alizep_guard_staged_valuation();
                DROP TRIGGER "GuardValuationBatch" ON "ValuationBatches";
                DROP FUNCTION alizep_guard_batch();
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_JournalValuations_ValuationBatches_OrganisationId_BatchId",
                table: "JournalValuations");

            migrationBuilder.DropTable(
                name: "ValuationBatches");

            migrationBuilder.DropIndex(
                name: "IX_JournalValuations_OrganisationId_BatchId_VersionId",
                table: "JournalValuations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalValuations_Publication",
                table: "JournalValuations");

            migrationBuilder.DropColumn(
                name: "BatchId",
                table: "JournalValuations");

            migrationBuilder.AlterColumn<long>(
                name: "Revision",
                table: "JournalValuations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);
        }
    }
}
