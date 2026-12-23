using System.Text.RegularExpressions;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class RepairSelfTest
{
    public static async Task<string> CreateAsync()
    {
        var database = "SevenPostingRepairChecks_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true };
        var masterConnection = new SqlConnectionStringBuilder(connection.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(masterConnection.ConnectionString);
        await master.OpenAsync();
        await using var create = master.CreateCommand();
        create.CommandText = "CREATE DATABASE [" + database + "]";
        await create.ExecuteNonQueryAsync();
        await using var context = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlServer(connection.ConnectionString).Options);
        try
        {
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA expenses");
            await context.Database.ExecuteSqlRawAsync("CREATE TABLE expenses.Companies(Id int PRIMARY KEY,Name nvarchar(160),Country nvarchar(2),Currency nvarchar(3)); INSERT expenses.Companies VALUES(2,'Amnikon - Turbhe','IN','INR');");
            foreach (var batch in Regex.Split(context.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await context.Database.ExecuteSqlRawAsync(batch);
                }
            }
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA purchases");
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA sales");
            await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA banking");
            await context.Database.ExecuteSqlRawAsync("""
                SET IDENTITY_INSERT accounting.Accounts ON;
                INSERT accounting.Accounts(Id,CompanyId,Code,Name,Type,NormalBalance,ParentAccountId,IsPostingAccount,IsControlAccount,IsSystemAccount,SystemKey,IsActive,Description,CreatedDate) VALUES
                (381,2,'5290','General Expenses','Expense','Debit',NULL,1,0,1,'GENERAL_EXPENSES',1,'',GETUTCDATE()),
                (343,2,'1171','Input CGST','Asset','Debit',NULL,1,1,1,'INPUT_CGST',1,'',GETUTCDATE()),
                (344,2,'1172','Input SGST','Asset','Debit',NULL,1,1,1,'INPUT_SGST',1,'',GETUTCDATE()),
                (352,2,'2110','Accounts Payable','Liability','Credit',NULL,1,1,1,'ACCOUNTS_PAYABLE',1,'',GETUTCDATE()),
                (378,2,'1121','Bank','Asset','Debit',NULL,1,0,0,NULL,1,'',GETUTCDATE());
                SET IDENTITY_INSERT accounting.Accounts OFF;
                CREATE TABLE purchases.Bills(Id int PRIMARY KEY,BillNumber nvarchar(50),VendorId uniqueidentifier,Branch nvarchar(100),Currency nvarchar(3),BillDate date,GrandTotal decimal(18,4),TaxTotal decimal(18,4),TaxTreatment nvarchar(50),Status nvarchar(20),ModifiedDate datetime2 NULL);
                INSERT purchases.Bills VALUES(4,'BILL-02-2026-000003','11111111-1111-1111-1111-111111111111','Turbhe','INR','20261206',3540,540,'IndiaCgstSgst','Issued',NULL);
                CREATE TABLE purchases.BillItems(Id int PRIMARY KEY,BillId int,AccountCode nvarchar(30),LineSubTotal decimal(18,4),DiscountAmount decimal(18,4),TaxAmount decimal(18,4),LineTotal decimal(18,4));
                INSERT purchases.BillItems VALUES(4,4,'1140',3000,0,540,3540);
                CREATE TABLE purchases.VendorCredits(Id int PRIMARY KEY,VendorCreditNumber nvarchar(50),VendorId uniqueidentifier,Branch nvarchar(100),Currency nvarchar(3),CreditDate date,GrandTotal decimal(18,4),TaxTotal decimal(18,4),Status nvarchar(20));
                INSERT purchases.VendorCredits VALUES(1,'VCN-02-2026-000001','11111111-1111-1111-1111-111111111111','Turbhe','INR','20261203',1000,0,'Issued');
                CREATE TABLE expenses.Expenses(Id int PRIMARY KEY,CompanyId int,Amount decimal(18,4),Currency nvarchar(3),Date date,Status nvarchar(20),Reference nvarchar(100));
                INSERT expenses.Expenses VALUES(2,2,500,'INR','20261201','Recorded','TEST-EXP-TURBHE-20261201-01');
                CREATE TABLE expenses.BankAccounts(Id int PRIMARY KEY,AccountingAccountId int);
                INSERT expenses.BankAccounts VALUES(2,378);
                CREATE TABLE banking.BankTransactions(Id int PRIMARY KEY,Status nvarchar(20),Direction int,Amount decimal(18,4),Currency nvarchar(3),CompanyId int,BankAccountId int);
                INSERT banking.BankTransactions VALUES(190,'Posted',2,500,'INR',2,2),(194,'Draft',1,106.2,'INR',2,2),(199,'Draft',1,200,'INR',2,2),(200,'Draft',1,200,'INR',2,2),(201,'Draft',1,35400,'INR',2,2);
                CREATE TABLE banking.PaymentBankingLinks(Source nvarchar(20),SourcePaymentId int,BankTransactionId int,AccountingState nvarchar(20),AccountingMessage nvarchar(1000),UpdatedAtUtc datetime2,AccountingJournalEntryId int NULL);
                INSERT banking.PaymentBankingLinks VALUES('Expense',2,190,'Pending','',GETUTCDATE(),NULL),('Received',3,194,'Pending','',GETUTCDATE(),NULL),('Received',8,199,'Pending','',GETUTCDATE(),NULL),('Received',9,200,'Pending','',GETUTCDATE(),NULL),('Received',10,201,'Pending','',GETUTCDATE(),NULL);
                CREATE TABLE sales.SalesInvoicePayments(Id int PRIMARY KEY,PaymentNumber nvarchar(50),Amount decimal(18,4),Status nvarchar(20));
                INSERT sales.SalesInvoicePayments VALUES(3,'PAY-02-2026-000002',106.2,'Recorded'),(8,'PAY-02-2026-000006',200,'Recorded'),(9,'PAY-02-2026-000007',200,'Recorded'),(10,'PAY-02-2026-000008',35400,'Recorded');
                """);
            return connection.ConnectionString;
        }
        catch
        {
            await context.Database.EnsureDeletedAsync();
            throw;
        }
    }
}
