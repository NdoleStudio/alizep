using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class DurableCorrectionJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CorrectionJobs",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Actor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SourceRevision = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Progress = table.Column<string>(type: "jsonb", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Chunk = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Dispatch = table.Column<long>(type: "bigint", nullable: false),
                    Evaluated = table.Column<int>(type: "integer", nullable: false),
                    Failure = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorrectionJobs", x => new { x.OrganisationId, x.Id });
                    table.CheckConstraint("CK_CorrectionJobs_State", "\"State\" IN ('queued','running','failed','completed') AND \"Attempts\" >= 0 AND \"Chunk\" >= 0 AND \"Dispatch\" >= 0 AND \"Evaluated\" >= 0");
                    table.ForeignKey(
                        name: "FK_CorrectionJobs_ValuationBatches_OrganisationId_Id",
                        columns: x => new { x.OrganisationId, x.Id },
                        principalTable: "ValuationBatches",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CorrectionJobs_DueAt_Id",
                table: "CorrectionJobs",
                columns: new[] { "DueAt", "Id" },
                filter: "\"State\" IN ('queued','running')");
            migrationBuilder.Sql("""
                CREATE INDEX "IX_CorrectionJobs_Cleanup" ON "CorrectionJobs" ("Id")
                WHERE "State" = 'failed' AND "Progress" = '{"cleanup":true}'::jsonb;
                CREATE INDEX "IX_CorrectionJobs_Exhausted" ON "CorrectionJobs" ("Id")
                WHERE "State" = 'failed' AND "Failure" = 'delivery_exhausted';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "CorrectionJobs" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "CorrectionJobs") THEN
                        RAISE EXCEPTION 'Cannot downgrade a ledger containing correction jobs';
                    END IF;
                END;
                $$;
                """);
            migrationBuilder.DropTable(
                name: "CorrectionJobs");
        }
    }
}
