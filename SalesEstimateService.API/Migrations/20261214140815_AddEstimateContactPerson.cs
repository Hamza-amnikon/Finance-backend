using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SalesEstimateService.API.Migrations
{
    /// <inheritdoc />
    public partial class AddEstimateContactPerson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContactPerson",
                schema: "estimates",
                table: "SalesEstimates",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContactPerson",
                schema: "estimates",
                table: "SalesEstimates");
        }
    }
}
