using AccountingService.API.Data;
using AccountingService.API.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AccountingService.API.Migrations
{
    [DbContext(typeof(AccountingDbContext))]
    [Migration("20261229090000_IndexAuditRoutineSynchronization")]
    public class IndexAuditRoutineSynchronization : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AuditHistoryPerformanceSql.Create);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS IX_AuditEvents_RoutineSynchronization_Id ON audit.Events;
                IF COL_LENGTH(N'audit.Events',N'IsRoutineSynchronization') IS NOT NULL
                    ALTER TABLE audit.Events DROP COLUMN IsRoutineSynchronization;
                """);
        }
    }
}
