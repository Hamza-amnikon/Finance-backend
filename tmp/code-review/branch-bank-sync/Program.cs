using System.Data;
using BankingService.API.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Services;
using PaymentMadeService.API.Data;
using PaymentMadeService.API.Services;

var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "SalesInvoiceService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddUserSecrets("merit-sales-invoice-service")
    .AddEnvironmentVariables()
    .Build();
var connection = configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Missing database configuration.");
await using var invoices = new SalesInvoiceDbContext(
    new DbContextOptionsBuilder<SalesInvoiceDbContext>().UseSqlServer(connection).Options);
await using var bills = new PaymentMadeDbContext(
    new DbContextOptionsBuilder<PaymentMadeDbContext>().UseSqlServer(connection).Options);
await using var banking = new BankingDbContext(
    new DbContextOptionsBuilder<BankingDbContext>().UseSqlServer(connection).Options);
if (args.Contains("--claim-mode-schema"))
{
    await invoices.Database.ExecuteSqlRawAsync("""
        IF COL_LENGTH(N'expenses.ExpenseClaims', N'PaymentMode') IS NULL
            ALTER TABLE expenses.ExpenseClaims ADD PaymentMode nvarchar(50) NOT NULL
                CONSTRAINT DF_ExpenseClaims_PaymentMode DEFAULT N'';
        """);
    var hasColumn = await invoices.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS [Value] FROM sys.columns
        WHERE object_id = OBJECT_ID(N'expenses.ExpenseClaims') AND name = N'PaymentMode'
        """).SingleAsync();
    if (hasColumn != 1)
    {
        throw new InvalidOperationException("Claim payment mode column is missing.");
    }
    Console.WriteLine("VERIFIED: Expense claim PaymentMode column exists; historical claims keep an unspecified mode.");
    return;
}

if (args.Contains("--expense-mode-schema"))
{
    await invoices.Database.ExecuteSqlRawAsync("""
        IF COL_LENGTH(N'expenses.Expenses', N'PaymentMode') IS NULL
            ALTER TABLE expenses.Expenses ADD PaymentMode nvarchar(50) NOT NULL
                CONSTRAINT DF_Expenses_PaymentMode DEFAULT N'';
        """);
    var hasColumn = await invoices.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS [Value] FROM sys.columns
        WHERE object_id = OBJECT_ID(N'expenses.Expenses') AND name = N'PaymentMode'
        """).SingleAsync();
    if (hasColumn != 1)
    {
        throw new InvalidOperationException("Expense payment mode column is missing.");
    }
    Console.WriteLine("VERIFIED: Expense PaymentMode column exists; historical rows keep an unspecified payment mode.");
    return;
}

if (args.Contains("--payment-modes"))
{
    await using var modeTransaction = await invoices.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    const string combinedName = "NEFT/RTGS/IMPS";
    var mode = await invoices.PaymentModes.SingleOrDefaultAsync(row => row.Name == combinedName);
    if (mode == null)
    {
        invoices.PaymentModes.Add(new SalesInvoiceService.API.Models.PaymentMode
        {
            Name = combinedName,
            IsActive = true
        });
    }
    else
    {
        mode.IsActive = true;
    }
    await invoices.SaveChangesAsync();
    await modeTransaction.CommitAsync();
    var names = new[] { "Cash", "Cheque", combinedName };
    var modes = await invoices.PaymentModes.AsNoTracking()
        .Where(row => row.IsActive && names.Contains(row.Name))
        .Select(row => new { row.Id, row.Name }).ToListAsync();
    if (modes.Count != 3)
    {
        throw new InvalidOperationException("The three requested payment modes are not all active.");
    }
    foreach (var item in modes)
    {
        Console.WriteLine($"AVAILABLE: id={item.Id}, mode={item.Name}");
    }
    return;
}

var branches = await invoices.BranchMasters.AsNoTracking().Where(branch => branch.IsActive).ToListAsync();
var apply = args.Contains("--apply");
var verify = args.Contains("--verify");

if (!verify)
{
    await using var transaction = await banking.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    var accounts = await banking.BankAccounts.Where(account => account.IsActive).ToListAsync();
    var planned = new Dictionary<int, (string Number, string Bank, string Holder)>();
    foreach (var branch in branches)
    {
        if (branch.AccountingCompanyId == null)
        {
            throw new InvalidOperationException($"Branch {branch.Name} has no accounting company.");
        }

        var configuredNumber = string.IsNullOrWhiteSpace(branch.BankAccountNumber)
            ? branch.BankIban.Trim()
            : branch.BankAccountNumber.Trim();
        if (Normalize(configuredNumber).Length == 0 || configuredNumber.Length > 50 ||
            branch.BankName.Trim().Length > 160 || branch.BankAccountName.Trim().Length > 160)
        {
            throw new InvalidOperationException($"Check bank settings lengths and account number for {branch.Name}.");
        }

        var candidates = accounts.Where(account => account.CompanyId == branch.AccountingCompanyId).ToList();
        if (candidates.Count > 1)
        {
            candidates = candidates.Where(account => Normalize(account.AccountNumber) == Normalize(configuredNumber)).ToList();
        }
        if (candidates.Count != 1 || !candidates[0].AccountingAccountId.HasValue)
        {
            throw new InvalidOperationException($"No unique linked bank account for {branch.Name}.");
        }

        var account = candidates[0];
        var desired = (Number: configuredNumber, Bank: branch.BankName.Trim(), Holder: branch.BankAccountName.Trim());
        if (planned.TryGetValue(account.Id, out var previous) && previous != desired)
        {
            throw new InvalidOperationException("Branches sharing a bank account have conflicting bank settings.");
        }
        planned[account.Id] = desired;
        Console.WriteLine($"{(apply ? "SYNC" : "PLAN")}: {branch.Name}, bankId={account.Id}, bankName='{desired.Bank}', holderConfigured={desired.Holder.Length > 0}, currency={account.Currency}, ledger={account.AccountingAccountId}, accountNumberChanges={Normalize(account.AccountNumber) != Normalize(configuredNumber)}");

        if (apply)
        {
            var normalized = Normalize(configuredNumber);
            account.AccountNumber = configuredNumber;
            account.LastFour = normalized.Length > 4 ? normalized[^4..] : normalized;
            account.BankName = desired.Bank;
            if (desired.Holder.Length > 0)
            {
                account.Name = desired.Holder;
            }
            account.ModifiedDate = DateTime.UtcNow;
        }
    }

    if (apply)
    {
        await banking.SaveChangesAsync();
        await transaction.CommitAsync();
        Console.WriteLine("COMMITTED: branch bank details synchronized; ledger links, currencies and balances preserved.");
    }
    else
    {
        await transaction.RollbackAsync();
    }
}

if (verify || apply)
{
    foreach (var branch in branches)
    {
        var receiving = await InvoiceReceivingBankResolver.ResolveAsync(invoices, branch.Name, default);
        var paying = await BillPayingBankResolver.ResolveAsync(bills, branch.Name, default);
        if (receiving.BankName != branch.BankName.Trim() || paying.BankName != branch.BankName.Trim() ||
            receiving.Name != branch.BankAccountName.Trim() || paying.Name != branch.BankAccountName.Trim())
        {
            throw new InvalidOperationException("Payment bank display differs from Billing Branch Settings.");
        }
        Console.WriteLine($"VERIFIED: {branch.Name}, invoiceBank={receiving.Id}, billBank={paying.Id}, displayed bank details match Billing Branch Settings.");
    }
}

static string Normalize(string value)
{
    return string.Concat(value.Where(character => !char.IsWhiteSpace(character) && character != '-')).ToUpperInvariant();
}
