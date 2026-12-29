using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    /// <inheritdoc />
    public partial class RatePreviewIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RatePreview",
                table: "CorrectionJobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "CorrectionJobs" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "CorrectionJobs" WHERE "RatePreview") THEN
                        RAISE EXCEPTION 'Cannot discard rate preview identities';
                    END IF;
                END;
                $$;
                """);
            migrationBuilder.DropColumn(
                name: "RatePreview",
                table: "CorrectionJobs");
        }
    }
}
