using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class LedgerAdministration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LedgerAccounts",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Classification = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Archived = table.Column<bool>(type: "boolean", nullable: false),
                    Native = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: true),
                    Book = table.Column<decimal>(type: "numeric(22,2)", precision: 22, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerAccounts", x => new { x.OrganisationId, x.Id });
                    table.CheckConstraint("CK_LedgerAccounts_Classification", "\"Classification\" IN ('asset', 'liability', 'equity', 'income', 'expense')");
                    table.CheckConstraint("CK_LedgerAccounts_Currency", "\"Currency\" IS NULL OR \"Currency\" IN ('XAF', 'NGN', 'USD', 'EUR')");
                    table.CheckConstraint("CK_LedgerAccounts_Parent", "\"ParentId\" IS NULL OR \"ParentId\" <> \"Id\"");
                    table.CheckConstraint("CK_LedgerAccounts_Position", "(\"Kind\" = 'wallet' AND \"Classification\" = 'asset' AND \"Currency\" IS NOT NULL\n    AND \"Native\" IS NOT NULL AND \"Book\" IS NOT NULL\n    AND \"Native\" <> 'NaN'::numeric AND \"Book\" <> 'NaN'::numeric\n    AND (\"Book\" = 0 OR sign(\"Book\") = sign(\"Native\"))\n    AND (NOT \"Archived\" OR (\"Native\" = 0 AND \"Book\" = 0)))\nOR (\"Kind\" IN ('group', 'category') AND \"Native\" IS NULL AND \"Book\" IS NULL\n    AND (\"Kind\" = 'group') = (\"Currency\" IS NULL))");
                    table.ForeignKey(
                        name: "FK_LedgerAccounts_LedgerAccounts_OrganisationId_ParentId",
                        columns: x => new { x.OrganisationId, x.ParentId },
                        principalTable: "LedgerAccounts",
                        principalColumns: new[] { "OrganisationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LedgerAccounts_Organisations_OrganisationId",
                        column: x => x.OrganisationId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LedgerReceipts",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Caller = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Key = table.Column<Guid>(type: "uuid", nullable: false),
                    Operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Fingerprint = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Response = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerReceipts", x => new { x.OrganisationId, x.Caller, x.Key });
                    table.ForeignKey(
                        name: "FK_LedgerReceipts_Organisations_OrganisationId",
                        column: x => x.OrganisationId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LedgerRevisions",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ChangedIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerRevisions", x => new { x.OrganisationId, x.Number });
                    table.CheckConstraint("CK_LedgerRevisions_Number", "\"Number\" > 0");
                    table.ForeignKey(
                        name: "FK_LedgerRevisions_Organisations_OrganisationId",
                        column: x => x.OrganisationId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RatePoints",
                columns: table => new
                {
                    OrganisationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    PreviousId = table.Column<Guid>(type: "uuid", nullable: true),
                    Rate = table.Column<decimal>(type: "numeric(24,12)", precision: 24, scale: 12, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RatePoints", x => new { x.OrganisationId, x.Id });
                    table.UniqueConstraint("AK_RatePoints_OrganisationId_Currency_EffectiveFrom_Id", x => new { x.OrganisationId, x.Currency, x.EffectiveFrom, x.Id });
                    table.CheckConstraint("CK_RatePoints_Currency", "\"Currency\" IN ('XAF', 'NGN', 'USD', 'EUR')");
                    table.CheckConstraint("CK_RatePoints_Previous", "\"PreviousId\" IS NULL OR \"PreviousId\" <> \"Id\"");
                    table.CheckConstraint("CK_RatePoints_Rate", "(\"Rate\" IS NULL AND \"PreviousId\" IS NOT NULL)\nOR (\"Rate\" IS NOT NULL AND \"Rate\" > 0 AND \"Rate\" <> 'NaN'::numeric)");
                    table.ForeignKey(
                        name: "FK_RatePoints_LedgerRevisions_OrganisationId_Revision",
                        columns: x => new { x.OrganisationId, x.Revision },
                        principalTable: "LedgerRevisions",
                        principalColumns: new[] { "OrganisationId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RatePoints_RatePoints_OrganisationId_Currency_EffectiveFrom~",
                        columns: x => new { x.OrganisationId, x.Currency, x.EffectiveFrom, x.PreviousId },
                        principalTable: "RatePoints",
                        principalColumns: new[] { "OrganisationId", "Currency", "EffectiveFrom", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LedgerAccounts_OrganisationId_Code",
                table: "LedgerAccounts",
                columns: new[] { "OrganisationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LedgerAccounts_OrganisationId_ParentId",
                table: "LedgerAccounts",
                columns: new[] { "OrganisationId", "ParentId" });

            migrationBuilder.CreateIndex(
                name: "IX_RatePoints_OrganisationId_Currency_EffectiveFrom",
                table: "RatePoints",
                columns: new[] { "OrganisationId", "Currency", "EffectiveFrom" },
                unique: true,
                filter: "\"PreviousId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RatePoints_OrganisationId_Currency_EffectiveFrom_PreviousId",
                table: "RatePoints",
                columns: new[] { "OrganisationId", "Currency", "EffectiveFrom", "PreviousId" });

            migrationBuilder.CreateIndex(
                name: "IX_RatePoints_OrganisationId_Currency_EffectiveFrom_Revision",
                table: "RatePoints",
                columns: new[] { "OrganisationId", "Currency", "EffectiveFrom", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RatePoints_OrganisationId_PreviousId",
                table: "RatePoints",
                columns: new[] { "OrganisationId", "PreviousId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RatePoints_OrganisationId_Revision",
                table: "RatePoints",
                columns: new[] { "OrganisationId", "Revision" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LedgerAccounts");

            migrationBuilder.DropTable(
                name: "LedgerReceipts");

            migrationBuilder.DropTable(
                name: "RatePoints");

            migrationBuilder.DropTable(
                name: "LedgerRevisions");
        }
    }
}
