using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUserTwoFactor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "two_factor_enabled_at_utc",
                schema: "public",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "two_factor_last_time_step",
                schema: "public",
                table: "users",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_pending_secret_protected",
                schema: "public",
                table: "users",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_recovery_code_hashes",
                schema: "public",
                table: "users",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_secret_protected",
                schema: "public",
                table: "users",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "two_factor_enabled_at_utc",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_last_time_step",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_pending_secret_protected",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_recovery_code_hashes",
                schema: "public",
                table: "users");

            migrationBuilder.DropColumn(
                name: "two_factor_secret_protected",
                schema: "public",
                table: "users");
        }
    }
}
