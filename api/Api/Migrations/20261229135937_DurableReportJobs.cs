using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class DurableReportJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    SourceRevision = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Chunk = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Dispatch = table.Column<long>(type: "bigint", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastInstant = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastJournal = table.Column<Guid>(type: "uuid", nullable: true),
                    PublicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Failure = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportJobs", x => new { x.OrganisationId, x.Id });
                    table.CheckConstraint("CK_ReportJobs_State", "\"State\" IN ('queued','running','failed','completed') AND \"Attempts\" >= 0 AND \"Chunk\" >= 0\nAND \"Dispatch\" >= 0 AND \"SourceRevision\" >= 0\nAND (\"LastInstant\" IS NULL) = (\"LastJournal\" IS NULL)\nAND (\"State\" = 'completed') = (\"PublicationId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ReportJobs_DailyMovementReports_OrganisationId_PublicationId",
                        columns: x => new { x.OrganisationId, x.PublicationId },
                        principalTable: "DailyMovementReports",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportJobs_Organisations_OrganisationId",
                        column: x => x.OrganisationId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportSubtotals",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    NativeDebit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    NativeCredit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    BookDebit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    BookCredit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportSubtotals", x => new { x.OrganisationId, x.JobId, x.AccountId });
                    table.ForeignKey(
                        name: "FK_ReportSubtotals_LedgerAccounts_OrganisationId_AccountId",
                        columns: x => new { x.OrganisationId, x.AccountId },
                        principalTable: "LedgerAccounts",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportSubtotals_ReportJobs_OrganisationId_JobId",
                        columns: x => new { x.OrganisationId, x.JobId },
                        principalTable: "ReportJobs",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_DueAt_Id",
                table: "ReportJobs",
                columns: new[] { "DueAt", "Id" },
                filter: "\"State\" IN ('queued','running')");

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_OrganisationId_Date_SourceRevision",
                table: "ReportJobs",
                columns: new[] { "OrganisationId", "Date", "SourceRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_OrganisationId_PublicationId",
                table: "ReportJobs",
                columns: new[] { "OrganisationId", "PublicationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportSubtotals_OrganisationId_AccountId",
                table: "ReportSubtotals",
                columns: new[] { "OrganisationId", "AccountId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportSubtotals");

            migrationBuilder.DropTable(
                name: "ReportJobs");
        }
    }
}
