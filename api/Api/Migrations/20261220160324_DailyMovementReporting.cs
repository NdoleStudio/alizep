using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class DailyMovementReporting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailyMovementReports",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    SourceRevision = table.Column<long>(type: "bigint", nullable: false),
                    SourceRecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    BaseCurrency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyMovementReports", x => new { x.OrganisationId, x.Id });
                    table.CheckConstraint("CK_DailyMovementReports_Source", "(\"SourceRevision\" = 0 AND \"SourceRecordedAt\" IS NULL)\nOR (\"SourceRevision\" > 0 AND \"SourceRecordedAt\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_DailyMovementReports_Organisations_OrganisationId",
                        column: x => x.OrganisationId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DailyMovementRows",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    NativeDebit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    NativeCredit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    BookDebit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false),
                    BookCredit = table.Column<decimal>(type: "numeric(28,2)", precision: 28, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyMovementRows", x => new { x.OrganisationId, x.ReportId, x.AccountId });
                    table.CheckConstraint("CK_DailyMovementRows_Amounts", "\"NativeDebit\" >= 0 AND \"NativeDebit\" <> 'NaN'::numeric\nAND \"NativeCredit\" >= 0 AND \"NativeCredit\" <> 'NaN'::numeric\nAND \"BookDebit\" >= 0 AND \"BookDebit\" <> 'NaN'::numeric\nAND \"BookCredit\" >= 0 AND \"BookCredit\" <> 'NaN'::numeric");
                    table.ForeignKey(
                        name: "FK_DailyMovementRows_DailyMovementReports_OrganisationId_Repor~",
                        columns: x => new { x.OrganisationId, x.ReportId },
                        principalTable: "DailyMovementReports",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DailyMovementRows_LedgerAccounts_OrganisationId_AccountId",
                        columns: x => new { x.OrganisationId, x.AccountId },
                        principalTable: "LedgerAccounts",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DailyMovementReports_OrganisationId_Date_SourceRevision",
                table: "DailyMovementReports",
                columns: new[] { "OrganisationId", "Date", "SourceRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DailyMovementRows_OrganisationId_AccountId",
                table: "DailyMovementRows",
                columns: new[] { "OrganisationId", "AccountId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyMovementRows");

            migrationBuilder.DropTable(
                name: "DailyMovementReports");
        }
    }
}
