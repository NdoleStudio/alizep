using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class LinkedRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FeeIndex",
                table: "JournalVersions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundAmount",
                table: "JournalVersions",
                type: "numeric(22,2)",
                precision: 22,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RefundOf",
                table: "JournalVersions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_RefundOf_FeeIndex",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "RefundOf", "FeeIndex" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_JournalVersions_Refund",
                table: "JournalVersions",
                sql: "(\"RefundOf\" IS NULL AND \"RefundAmount\" IS NULL AND \"FeeIndex\" IS NULL\n    AND \"Kind\" NOT IN ('customerRefund', 'providerRefund', 'feeRecovery'))\nOR (\"RefundOf\" IS NOT NULL AND \"RefundOf\" <> \"JournalId\" AND \"RefundAmount\" IS NOT NULL\n    AND \"RefundAmount\" > 0 AND \"RefundAmount\" <> 'NaN'::numeric\n    AND ((\"Kind\" IN ('customerRefund', 'providerRefund') AND \"FeeIndex\" IS NULL)\n        OR (\"Kind\" = 'feeRecovery' AND \"FeeIndex\" IS NOT NULL AND \"FeeIndex\" BETWEEN 0 AND 15)))");

            migrationBuilder.AddForeignKey(
                name: "FK_JournalVersions_Journals_OrganisationId_RefundOf",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "RefundOf" },
                principalTable: "Journals",
                principalColumns: new[] { "OrganisationId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_JournalVersions_Journals_OrganisationId_RefundOf",
                table: "JournalVersions");

            migrationBuilder.DropIndex(
                name: "IX_JournalVersions_OrganisationId_RefundOf_FeeIndex",
                table: "JournalVersions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JournalVersions_Refund",
                table: "JournalVersions");

            migrationBuilder.DropColumn(
                name: "FeeIndex",
                table: "JournalVersions");

            migrationBuilder.DropColumn(
                name: "RefundAmount",
                table: "JournalVersions");

            migrationBuilder.DropColumn(
                name: "RefundOf",
                table: "JournalVersions");
        }
    }
}
