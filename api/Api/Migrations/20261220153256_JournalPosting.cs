using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class JournalPosting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastEffectiveAt",
                table: "LedgerAccounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "JournalGroups",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Source = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalGroups", x => new { x.OrganisationId, x.Id });
                    table.ForeignKey(
                        name: "FK_JournalGroups_LedgerRevisions_OrganisationId_Revision",
                        columns: x => new { x.OrganisationId, x.Revision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Journals",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Journals", x => new { x.OrganisationId, x.Id });
                    table.ForeignKey(
                        name: "FK_Journals_JournalGroups_OrganisationId_GroupId",
                        columns: x => new { x.OrganisationId, x.GroupId },
                        principalTable: "JournalGroups",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JournalVersions",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JournalId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    EffectiveAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Facts = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalVersions", x => new { x.OrganisationId, x.Id });
                    table.ForeignKey(
                        name: "FK_JournalVersions_Journals_OrganisationId_JournalId",
                        columns: x => new { x.OrganisationId, x.JournalId },
                        principalTable: "Journals",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalVersions_LedgerRevisions_OrganisationId_Revision",
                        columns: x => new { x.OrganisationId, x.Revision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JournalValuations",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    PolicyVersion = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalValuations", x => new { x.OrganisationId, x.Id });
                    table.ForeignKey(
                        name: "FK_JournalValuations_JournalVersions_OrganisationId_VersionId",
                        columns: x => new { x.OrganisationId, x.VersionId },
                        principalTable: "JournalVersions",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalValuations_LedgerRevisions_OrganisationId_Revision",
                        columns: x => new { x.OrganisationId, x.Revision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JournalEntries",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValuationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Native = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: false),
                    Book = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: false),
                    Economic = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: false),
                    RatePointId = table.Column<Guid>(type: "uuid", nullable: true),
                    StatementReference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalEntries", x => new { x.OrganisationId, x.ValuationId, x.Ordinal });
                    table.CheckConstraint("CK_JournalEntries_Amounts", "\"Ordinal\" > 0 AND \"Native\" <> 'NaN'::numeric AND \"Book\" <> 'NaN'::numeric AND \"Economic\" <> 'NaN'::numeric\nAND (\"Native\" <> 0 OR \"Book\" <> 0 OR \"Economic\" <> 0)");
                    table.ForeignKey(
                        name: "FK_JournalEntries_JournalValuations_OrganisationId_ValuationId",
                        columns: x => new { x.OrganisationId, x.ValuationId },
                        principalTable: "JournalValuations",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalEntries_LedgerAccounts_OrganisationId_AccountId",
                        columns: x => new { x.OrganisationId, x.AccountId },
                        principalTable: "LedgerAccounts",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalEntries_RatePoints_OrganisationId_RatePointId",
                        columns: x => new { x.OrganisationId, x.RatePointId },
                        principalTable: "RatePoints",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_OrganisationId_AccountId_ValuationId",
                table: "JournalEntries",
                columns: new[] { "OrganisationId", "AccountId", "ValuationId" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_OrganisationId_RatePointId",
                table: "JournalEntries",
                columns: new[] { "OrganisationId", "RatePointId" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalGroups_OrganisationId_Reference_Id",
                table: "JournalGroups",
                columns: new[] { "OrganisationId", "Reference", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalGroups_OrganisationId_Revision",
                table: "JournalGroups",
                columns: new[] { "OrganisationId", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalGroups_OrganisationId_Source_ExternalId",
                table: "JournalGroups",
                columns: new[] { "OrganisationId", "Source", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Journals_OrganisationId_GroupId",
                table: "Journals",
                columns: new[] { "OrganisationId", "GroupId" });

            migrationBuilder.CreateIndex(
                name: "IX_Journals_OrganisationId_Sequence",
                table: "Journals",
                columns: new[] { "OrganisationId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Journals_OrganisationId_Source_ExternalId",
                table: "Journals",
                columns: new[] { "OrganisationId", "Source", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalValuations_OrganisationId_Revision",
                table: "JournalValuations",
                columns: new[] { "OrganisationId", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalValuations_OrganisationId_VersionId_Revision",
                table: "JournalValuations",
                columns: new[] { "OrganisationId", "VersionId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_EffectiveAt_JournalId",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "EffectiveAt", "JournalId" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_JournalId_Revision",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "JournalId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_Revision",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "Revision" });

            migrationBuilder.Sql("""
                CREATE FUNCTION alizep_check_journal_balance(org uuid, valuation uuid) RETURNS void
                LANGUAGE plpgsql AS $$
                BEGIN
                    -- Serialize checks for writers changing the same valuation, including repeatable reads.
                    UPDATE "JournalValuations" SET "PolicyVersion" = "PolicyVersion"
                    WHERE "OrganisationId" = org AND "Id" = valuation;
                    IF FOUND AND NOT EXISTS (
                        SELECT 1 FROM "JournalEntries"
                        WHERE "OrganisationId" = org AND "ValuationId" = valuation
                        HAVING count(*) > 0 AND sum("Book") = 0 AND sum("Economic") = 0
                    ) THEN
                        RAISE EXCEPTION 'Journal valuation must have balanced entries'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'CK_JournalValuations_Balanced';
                    END IF;
                END;
                $$;

                CREATE FUNCTION alizep_check_journal_valuation() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM alizep_check_journal_balance(NEW."OrganisationId", NEW."Id");
                    RETURN NULL;
                END;
                $$;

                CREATE FUNCTION alizep_check_journal_entry() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP <> 'DELETE' THEN
                        PERFORM alizep_check_journal_balance(NEW."OrganisationId", NEW."ValuationId");
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND
                        (OLD."OrganisationId", OLD."ValuationId") <> (NEW."OrganisationId", NEW."ValuationId")) THEN
                        PERFORM alizep_check_journal_balance(OLD."OrganisationId", OLD."ValuationId");
                    END IF;
                    RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER "CK_JournalValuations_Balanced"
                AFTER INSERT OR UPDATE OF "OrganisationId", "Id" ON "JournalValuations" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION alizep_check_journal_valuation();

                CREATE CONSTRAINT TRIGGER "CK_JournalEntries_Balanced"
                AFTER INSERT OR UPDATE OR DELETE ON "JournalEntries" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION alizep_check_journal_entry();

                CREATE FUNCTION alizep_check_journal_publication(org uuid, version_id uuid) RETURNS void
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "JournalVersions" AS v
                        WHERE v."OrganisationId" = org AND v."Id" = version_id
                          AND NOT EXISTS (
                            SELECT 1 FROM "JournalValuations" AS a
                            WHERE a."OrganisationId" = org AND a."VersionId" = version_id AND a."Revision" = v."Revision"
                          )
                    ) THEN
                        RAISE EXCEPTION 'Published journal version must have an initial valuation'
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'CK_JournalVersions_Valuation';
                    END IF;
                END;
                $$;

                CREATE FUNCTION alizep_check_new_journal_version() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM alizep_check_journal_publication(NEW."OrganisationId", NEW."Id");
                    RETURN NULL;
                END;
                $$;

                CREATE FUNCTION alizep_check_removed_journal_valuation() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM alizep_check_journal_publication(OLD."OrganisationId", OLD."VersionId");
                    RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER "CK_JournalVersions_Valuation"
                AFTER INSERT OR UPDATE OF "OrganisationId", "Id", "Revision" ON "JournalVersions" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION alizep_check_new_journal_version();

                CREATE CONSTRAINT TRIGGER "CK_JournalValuations_Initial"
                AFTER DELETE OR UPDATE OF "OrganisationId", "VersionId", "Revision" ON "JournalValuations"
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION alizep_check_removed_journal_valuation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JournalEntries");

            migrationBuilder.DropTable(
                name: "JournalValuations");

            migrationBuilder.DropTable(
                name: "JournalVersions");

            migrationBuilder.Sql("""
                DROP FUNCTION alizep_check_removed_journal_valuation();
                DROP FUNCTION alizep_check_new_journal_version();
                DROP FUNCTION alizep_check_journal_publication(uuid, uuid);
                DROP FUNCTION alizep_check_journal_entry();
                DROP FUNCTION alizep_check_journal_valuation();
                DROP FUNCTION alizep_check_journal_balance(uuid, uuid);
                """);

            migrationBuilder.DropTable(
                name: "Journals");

            migrationBuilder.DropTable(
                name: "JournalGroups");

            migrationBuilder.DropColumn(
                name: "LastEffectiveAt",
                table: "LedgerAccounts");
        }
    }
}
