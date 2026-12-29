using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class ReportCleanupIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CleanupPending",
                table: "ReportJobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_Id_OrganisationId",
                table: "ReportJobs",
                columns: new[] { "Id", "OrganisationId" },
                filter: "\"CleanupPending\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ReportJobs_Id_OrganisationId",
                table: "ReportJobs");

            migrationBuilder.DropColumn(
                name: "CleanupPending",
                table: "ReportJobs");
        }
    }
}
