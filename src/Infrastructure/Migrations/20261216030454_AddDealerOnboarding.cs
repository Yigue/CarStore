using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDealerOnboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "onboarding_dismissed_at_utc",
                schema: "public",
                table: "dealer_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "onboarding_public_site_visited_at_utc",
                schema: "public",
                table: "dealer_settings",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "onboarding_dismissed_at_utc",
                schema: "public",
                table: "dealer_settings");

            migrationBuilder.DropColumn(
                name: "onboarding_public_site_visited_at_utc",
                schema: "public",
                table: "dealer_settings");
        }
    }
}
