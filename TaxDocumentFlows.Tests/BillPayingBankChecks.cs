using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PaymentMadeService.API.Data;
using PaymentMadeService.API.Services;
using System.Text.Json;

internal static class BillPayingBankChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new PaymentMadeDbContext(
            new DbContextOptionsBuilder<PaymentMadeDbContext>().UseSqlite(connection).Options);
        await context.Database.ExecuteSqlRawAsync("""
            ATTACH DATABASE ':memory:' AS amnikon;
            CREATE TABLE amnikon.Branches (
                Id INTEGER, Name TEXT, IsActive INTEGER, AccountingCompanyId INTEGER,
                BankAccountNumber TEXT, BankName TEXT, BankAccountName TEXT, BankIban TEXT);
            INSERT INTO Branches VALUES(1,'Turbhe',1,10,'0012-3456 7890','Branch bank','  Branch holder  ','');
            ATTACH DATABASE ':memory:' AS expenses;
            CREATE TABLE expenses.BankAccounts (
                Id INTEGER, CompanyId INTEGER, Name TEXT, BankName TEXT, AccountNumber TEXT,
                LastFour TEXT, Currency TEXT, CurrencyDecimalPlaces INTEGER,
                IsActive INTEGER, AccountingAccountId INTEGER);
            INSERT INTO expenses.BankAccounts VALUES
                (1,10,'Registered holder','Registered bank','001234567890','0000','INR',2,1,100),
                (2,20,'Other company','Branch bank','001234567890','7890','INR',2,1,200),
                (3,10,'Other account','Branch bank','999999999999','9999','INR',2,1,101),
                (4,10,'Inactive account','Branch bank','001234567890','7890','INR',2,0,102);
            """);

        var account = await BillPayingBankResolver.ResolveAsync(context, "Turbhe", default);
        Check(account.Id == 1 && account.Currency == "INR",
            "The billing branch account number selects its own active company bank, preserving leading zeros");
        Check(account.Name == "Branch holder" && account.BankName == "Branch bank" && account.LastFour == "7890",
            "Displayed bank name, holder and account details come from Billing Branch Settings");
        Check(!JsonSerializer.Serialize(account).Contains("001234567890"),
            "The lookup does not expose the full bank account number");

        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET Currency='AED',CurrencyDecimalPlaces=3 WHERE Id=1");
        account = await BillPayingBankResolver.ResolveAsync(context, "Turbhe", default);
        Check(account.Currency == "AED" && account.CurrencyDecimalPlaces == 3,
            "The paying bank currency is preserved for converted bill payments");

        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET AccountingAccountId=NULL WHERE Id=1");
        await Reject(context, "Turbhe", "An account without an accounting ledger is rejected");
        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET AccountingAccountId=100 WHERE Id=1");

        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET AccountNumber='001234567890' WHERE Id=3");
        await Reject(context, "Turbhe", "Duplicate matching bank accounts are rejected instead of choosing one");
        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET BankAccountNumber='missing'");
        await Reject(context, "Turbhe", "Multiple company banks with no matching account number remain blocked");
        await context.Database.ExecuteSqlRawAsync("DELETE FROM expenses.BankAccounts WHERE Id=3");

        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET BankAccountNumber='missing'");
        await Reject(context, "Turbhe", "A sole company bank cannot override the bank in Billing Branch Settings");
        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET BankAccountNumber='001234567890'");
        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET AccountingAccountId=NULL WHERE Id=1");
        await Reject(context, "Turbhe", "The sole active bank still requires an accounting ledger");
        await context.Database.ExecuteSqlRawAsync("UPDATE expenses.BankAccounts SET AccountingAccountId=100 WHERE Id=1");
        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET BankAccountNumber=''");
        await Reject(context, "Turbhe", "Missing branch bank details cannot fall back to Bank Accounts");
        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET BankIban='001234567890'");
        Check((await BillPayingBankResolver.ResolveAsync(context, "Turbhe", default)).Id == 1,
            "The configured branch IBAN can identify the linked bank account");

        await Reject(context, "Dubai", "A missing branch cannot supply a paying bank");
        await context.Database.ExecuteSqlRawAsync("UPDATE Branches SET AccountingCompanyId=NULL");
        await Reject(context, "Turbhe", "A branch without an accounting company is rejected");
    }

    private static async Task Reject(PaymentMadeDbContext context, string branch, string message)
    {
        try
        {
            await BillPayingBankResolver.ResolveAsync(context, branch, default);
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine("PASS: " + message);
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }
}
