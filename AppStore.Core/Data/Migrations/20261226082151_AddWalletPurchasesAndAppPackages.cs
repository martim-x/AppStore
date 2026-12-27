using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppStore.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWalletPurchasesAndAppPackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "balance",
                table: "users",
                type: "numeric(12,2)",
                nullable: false,
                defaultValue: 0m);
            // Ноль нужен только имеющимся строкам; новые балансы записывает приложение.
            migrationBuilder.Sql("ALTER TABLE users ALTER COLUMN balance DROP DEFAULT;");

            migrationBuilder.CreateTable(
                name: "app_packages",
                columns: table => new
                {
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    zip_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    unpacked_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    payload_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entry_exe_path = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_app_packages", x => x.app_id);
                    table.CheckConstraint("ck_app_packages_sizes", "zip_size_bytes > 0 AND unpacked_size_bytes > 0");
                    table.ForeignKey(
                        name: "FK_app_packages_apps_app_id",
                        column: x => x.app_id,
                        principalTable: "apps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchases",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_paid = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    purchased_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_purchases", x => new { x.user_id, x.app_id });
                    table.CheckConstraint("ck_purchases_price_paid", "price_paid >= 0 AND price_paid <> 'NaN'::numeric");
                    table.ForeignKey(
                        name: "FK_purchases_apps_app_id",
                        column: x => x.app_id,
                        principalTable: "apps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_purchases_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_balance",
                table: "users",
                sql: "balance >= 0 AND balance <> 'NaN'::numeric");

            migrationBuilder.CreateIndex(
                name: "ix_purchases_app_id",
                table: "purchases",
                column: "app_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "app_packages");

            migrationBuilder.DropTable(
                name: "purchases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_balance",
                table: "users");

            migrationBuilder.DropColumn(
                name: "balance",
                table: "users");
        }
    }
}
