using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class JournalVoidPublication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER FUNCTION alizep_check_journal_publication(uuid, uuid) RENAME TO alizep_check_initial_valuation;
                CREATE FUNCTION alizep_check_journal_publication(org uuid, version_id uuid) RETURNS void
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "JournalVersions" v WHERE v."OrganisationId" = org
                        AND v."Id" = version_id AND v."Kind" = 'void') THEN
                        IF EXISTS (SELECT 1 FROM "JournalValuations" a
                            WHERE a."OrganisationId" = org AND a."VersionId" = version_id) THEN
                            RAISE EXCEPTION 'Void versions cannot have valuations'
                                USING ERRCODE = 'check_violation', CONSTRAINT = 'CK_JournalVersions_Void';
                        END IF;
                    ELSE
                        PERFORM alizep_check_initial_valuation(org, version_id);
                    END IF;
                END;
                $$;

                CREATE FUNCTION alizep_verify_valuation_parent() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM alizep_check_journal_publication(NEW."OrganisationId", NEW."VersionId");
                    RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER "CK_JournalValuations_NonVoid"
                AFTER INSERT OR UPDATE OF "OrganisationId", "VersionId" ON "JournalValuations"
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION alizep_verify_valuation_parent();

                CREATE CONSTRAINT TRIGGER "CK_JournalVersions_Void"
                AFTER UPDATE OF "Kind" ON "JournalVersions"
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION alizep_check_new_journal_version();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "JournalVersions" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "JournalVersions" WHERE "Kind" = 'void') THEN
                        RAISE EXCEPTION 'Cannot downgrade a ledger containing voids';
                    END IF;
                END;
                $$;
                DROP TRIGGER "CK_JournalVersions_Void" ON "JournalVersions";
                DROP TRIGGER "CK_JournalValuations_NonVoid" ON "JournalValuations";
                DROP FUNCTION alizep_verify_valuation_parent();
                DROP FUNCTION alizep_check_journal_publication(uuid, uuid);
                ALTER FUNCTION alizep_check_initial_valuation(uuid, uuid) RENAME TO alizep_check_journal_publication;
                """);
        }
    }
}
