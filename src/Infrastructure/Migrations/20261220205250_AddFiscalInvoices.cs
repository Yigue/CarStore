using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFiscalInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fiscal_invoices",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    provider = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    payment_reference = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    related_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cae = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    cae_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    point_of_sale = table.Column<int>(type: "integer", nullable: true),
                    number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    document_type = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    issued_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    dealer_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fiscal_invoices", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_invoices_dealer_id_created_at_utc",
                schema: "public",
                table: "fiscal_invoices",
                columns: new[] { "dealer_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_invoices_payment_reference",
                schema: "public",
                table: "fiscal_invoices",
                column: "payment_reference");

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_invoices_status_next_attempt",
                schema: "public",
                table: "fiscal_invoices",
                columns: new[] { "status", "next_attempt_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_fiscal_invoices_source_key",
                schema: "public",
                table: "fiscal_invoices",
                column: "source_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fiscal_invoices",
                schema: "public");
        }
    }
}
