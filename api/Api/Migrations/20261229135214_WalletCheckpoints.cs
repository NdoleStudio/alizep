using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class WalletCheckpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WalletCheckpoints",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Through = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Native = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: false),
                    Book = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletCheckpoints", x => new { x.OrganisationId, x.AccountId, x.Revision });
                    table.CheckConstraint("CK_WalletCheckpoints_Position", "\"Native\" <> 'NaN'::numeric AND \"Book\" <> 'NaN'::numeric AND (\"Book\" = 0 OR sign(\"Native\") = sign(\"Book\"))");
                    table.ForeignKey(
                        name: "FK_WalletCheckpoints_LedgerAccounts_OrganisationId_AccountId",
                        columns: x => new { x.OrganisationId, x.AccountId },
                        principalTable: "LedgerAccounts",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WalletCheckpoints_LedgerRevisions_OrganisationId_Revision",
                        columns: x => new { x.OrganisationId, x.Revision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WalletCheckpoints_OrganisationId_AccountId_Through_Revision",
                table: "WalletCheckpoints",
                columns: new[] { "OrganisationId", "AccountId", "Through", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_WalletCheckpoints_OrganisationId_Revision",
                table: "WalletCheckpoints",
                columns: new[] { "OrganisationId", "Revision" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WalletCheckpoints");
        }
    }
}
