using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class JournalCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE INDEX "IX_JournalVersions_SourceWallet" ON "JournalVersions"
                    ("OrganisationId", ("Facts"->>'walletId'), "EffectiveAt");
                CREATE INDEX "IX_JournalVersions_TargetWallet" ON "JournalVersions"
                    ("OrganisationId", ("Facts"->>'destinationWalletId'), "EffectiveAt");
                """);
            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "JournalVersions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SupersedesId",
                table: "JournalVersions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_JournalVersions_OrganisationId_JournalId_Id",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "JournalId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_JournalId_SupersedesId",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "JournalId", "SupersedesId" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalVersions_OrganisationId_SupersedesId",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "SupersedesId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_JournalVersions_JournalVersions_OrganisationId_JournalId_Su~",
                table: "JournalVersions",
                columns: new[] { "OrganisationId", "JournalId", "SupersedesId" },
                principalTable: "JournalVersions",
                principalColumns: new[] { "OrganisationId", "JournalId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX "IX_JournalVersions_SourceWallet";
                DROP INDEX "IX_JournalVersions_TargetWallet";
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_JournalVersions_JournalVersions_OrganisationId_JournalId_Su~",
                table: "JournalVersions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_JournalVersions_OrganisationId_JournalId_Id",
                table: "JournalVersions");

            migrationBuilder.DropIndex(
                name: "IX_JournalVersions_OrganisationId_JournalId_SupersedesId",
                table: "JournalVersions");

            migrationBuilder.DropIndex(
                name: "IX_JournalVersions_OrganisationId_SupersedesId",
                table: "JournalVersions");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "JournalVersions");

            migrationBuilder.DropColumn(
                name: "SupersedesId",
                table: "JournalVersions");
        }
    }
}
