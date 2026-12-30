using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class OrganisationEventNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "AuditEvents" SET "Action" = 'organisation.created' WHERE "Action" = 'workspace.created';
                UPDATE "CorrectionJobs" SET "Failure" = 'organisation_disabled' WHERE "Failure" = 'workspace_disabled';
                UPDATE "ReportJobs" SET "Failure" = 'organisation_disabled' WHERE "Failure" = 'workspace_disabled';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "AuditEvents" SET "Action" = 'workspace.created' WHERE "Action" = 'organisation.created';
                UPDATE "CorrectionJobs" SET "Failure" = 'workspace_disabled' WHERE "Failure" = 'organisation_disabled';
                UPDATE "ReportJobs" SET "Failure" = 'workspace_disabled' WHERE "Failure" = 'organisation_disabled';
                """);
        }
    }
}
