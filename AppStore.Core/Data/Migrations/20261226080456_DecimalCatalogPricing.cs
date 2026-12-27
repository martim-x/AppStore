using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppStore.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DecimalCatalogPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Use the round-trippable float representation instead of the direct
            // float-to-numeric cast, which can discard significant discount digits.
            migrationBuilder.Sql("SET LOCAL extra_float_digits = 3;");
            migrationBuilder.Sql("LOCK TABLE apps IN ACCESS EXCLUSIVE MODE;");
            migrationBuilder.Sql("""
                DO $pricing$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM apps
                        WHERE price::text::numeric NOT BETWEEN 0 AND 9999999999.99
                           OR price::text::numeric <> round(price::text::numeric, 2)
                    ) THEN
                        RAISE EXCEPTION 'Cannot migrate apps.price: expected finite values in [0, 9999999999.99] without fractional cents';
                    END IF;
                    IF EXISTS (
                        SELECT 1 FROM apps
                        WHERE discount_percent::text::numeric NOT BETWEEN 0 AND 99
                           OR discount_percent::text::numeric <> trunc(discount_percent::text::numeric, 28)
                    ) THEN
                        RAISE EXCEPTION 'Cannot migrate apps.discount_percent: expected null or values in [0, 99] representable as decimal';
                    END IF;
                END;
                $pricing$;
                """);
            migrationBuilder.Sql("""
                ALTER TABLE apps
                    ALTER COLUMN price TYPE numeric(12,2) USING price::text::numeric,
                    ALTER COLUMN discount_percent TYPE numeric USING discount_percent::text::numeric;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_apps_discount_percent",
                table: "apps",
                sql: "discount_percent BETWEEN 0 AND 99");

            migrationBuilder.AddCheckConstraint(
                name: "ck_apps_price",
                table: "apps",
                sql: "price >= 0 AND price <> 'NaN'::numeric");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_apps_discount_percent",
                table: "apps");

            migrationBuilder.DropCheckConstraint(
                name: "ck_apps_price",
                table: "apps");

            migrationBuilder.AlterColumn<double>(
                name: "price",
                table: "apps",
                type: "double precision",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(12,2)");

            // The old floating-point schema cannot preserve all decimal discounts.
            migrationBuilder.AlterColumn<double>(
                name: "discount_percent",
                table: "apps",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);
        }
    }
}
