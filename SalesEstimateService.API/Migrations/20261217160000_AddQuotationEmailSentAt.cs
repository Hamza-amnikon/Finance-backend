using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SalesEstimateService.API.Data;

namespace SalesEstimateService.API.Migrations
{
    [DbContext(typeof(SalesEstimateDbContext))]
    [Migration("20261217160000_AddQuotationEmailSentAt")]
    public class AddQuotationEmailSentAt : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF COL_LENGTH(N'estimates.SalesEstimates', N'EmailSentAtUtc') IS NULL
                    ALTER TABLE estimates.SalesEstimates ADD EmailSentAtUtc datetime2 NULL;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("EmailSentAtUtc", "SalesEstimates", "estimates");
        }
    }
}
