using Microsoft.EntityFrameworkCore.Migrations;

namespace AppStore.Core.Data.Migrations
{
    public partial class ClearUnratedCatalogDefaults : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE apps AS a
                SET rating = 0, rating_count = 0
                WHERE (a.rating <> 0 OR a.rating_count <> 0)
                    AND NOT EXISTS (
                        SELECT 1 FROM app_ratings AS r WHERE r.app_id = a.id
                    );
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Demo ratings were not votes and must not be recreated.
        }
    }
}
