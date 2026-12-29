using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

// Deliberately separate prepare, rolled-back verification and explicit application.
// No application services, workers, migrations or EF change interceptors are loaded.
if (args.SequenceEqual(new[] { "--self-test" }))
{
    await MaintenanceLockSelfTest.RunAsync();
    return;
}
if (args.Length != 2 || args[0] is not ("prepare" or "verify" or "apply" or "run"))
{
    throw new ArgumentException("Usage: BusinessDataReset <prepare|verify|apply|run> <new-backup-folder>");
}
var mode = args[0];
var folder = Path.GetFullPath(args[1]);
var workspace = Path.GetFullPath(Directory.GetCurrentDirectory());
if (!folder.StartsWith(Path.Combine(workspace, "backups") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException("Use a backup folder inside this workspace's ignored backups directory.");
}
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(workspace, "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationName = "FinanceAuthorizedBusinessReset",
    ConnectTimeout = 15,
    ApplicationIntent = ApplicationIntent.ReadWrite
};
if (settings.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database. No reset attempted.");
}
await using var connection = new SqlConnection(settings.ConnectionString);
await connection.OpenAsync();
connection.InfoMessage += (_, message) => Console.WriteLine(message.Message);
var clear = new HashSet<string>(StringComparer.Ordinal)
{
    "accounting.JournalEntries", "accounting.JournalEntryLines", "audit.Events",
    "banking.BankReconciliations", "banking.BankStatementLines", "banking.BankTransactions", "banking.BankTransfers",
    "banking.InternalPaymentRequestLines", "banking.InternalPaymentRequests", "banking.InternalPaymentRequestTransfers", "banking.PaymentBankingLinks",
    "dbo.ClientMaster", "dbo.DocumentNumberCounters", "estimates.EstimateNumberCounters", "estimates.SalesEstimateItems", "estimates.SalesEstimates",
    "expenses.ExpenseClaimHistory", "expenses.ExpenseClaimReceipts", "expenses.ExpenseClaims", "expenses.Expenses", "expenses.PettyCashSpendings", "expenses.Receipts",
    "finance.ExchangeRateChecks", "purchases.BillItems", "purchases.BillNumberCounters", "purchases.Bills", "purchases.PaymentMadeNumberCounters", "purchases.PaymentsMade",
    "purchases.PurchaseOrderItems", "purchases.PurchaseOrderNumberCounters", "purchases.PurchaseOrders", "purchases.VendorCreditApplications", "purchases.VendorCreditItems",
    "purchases.VendorCreditNumberCounters", "purchases.VendorCredits", "purchases.VendorMaster", "sales.CreditNoteNumberCounters", "sales.CustomerCreditApplications",
    "sales.InvoiceNumberCounters", "sales.SalesCreditNoteItems", "sales.SalesCreditNotes", "sales.SalesInvoiceItems", "sales.SalesInvoicePayments", "sales.SalesInvoices"
};
var keep = new HashSet<string>(StringComparer.Ordinal)
{
    "accounting.Accounts", "accounting.TaxRates", "accounting.TaxTypes", "amnikon.Branches", "banking.PaymentBankingSettings", "dbo.countrymasters",
    "expenses.BankAccounts", "expenses.Companies", "finance.DailyExchangeRates", "sales.CurrencyMasters", "sales.OrganizationProfiles", "sales.PaymentModes",
    "sales.PaymentTerms", "security.Permissions", "security.RolePermissions", "security.Roles", "security.Users"
};
var tables = await Rows("SELECT s.name AS [schema],t.name AS [table] FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name");
var tableNames = tables.Select(row => row["schema"] + "." + row["table"]).ToArray();
foreach (var table in tableNames)
{
    if (table.Split('.')[1].Contains("MigrationsHistory", StringComparison.Ordinal))
    {
        keep.Add(table);
    }
    if (!clear.Contains(table) && !keep.Contains(table))
    {
        throw new InvalidOperationException("Unclassified table: " + table);
    }
}
if (clear.Any(table => !tableNames.Contains(table)))
{
    throw new InvalidOperationException("Expected transaction table is missing.");
}
var foreignKeys = await Rows("""
    SELECT OBJECT_SCHEMA_NAME(parent_object_id)+'.'+OBJECT_NAME(parent_object_id) AS child,
        OBJECT_SCHEMA_NAME(referenced_object_id)+'.'+OBJECT_NAME(referenced_object_id) AS parent,
        name,is_disabled AS isDisabled,is_not_trusted AS isNotTrusted FROM sys.foreign_keys ORDER BY name
    """);
if (foreignKeys.Any(row => clear.Contains((string)row["parent"]!) && !clear.Contains((string)row["child"]!)))
{
    throw new InvalidOperationException("A settings table references transaction data. Reset stopped.");
}
if (Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.tables WHERE temporal_type<>0")) != 0 ||
    Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.triggers WHERE parent_class=1 AND is_disabled=0")) != 0)
{
    throw new InvalidOperationException("Temporal tables or active triggers require separate review.");
}
var remaining = new HashSet<string>(clear);
var deleteOrder = new List<string>();
while (remaining.Count > 0)
{
    var ready = remaining.Where(parent => !foreignKeys.Any(row => (string)row["parent"]! == parent &&
        (string)row["child"]! != parent && remaining.Contains((string)row["child"]!))).Order().ToArray();
    if (ready.Length == 0)
    {
        throw new InvalidOperationException("Cyclic transaction foreign keys require separate review.");
    }
    deleteOrder.AddRange(ready);
    remaining.ExceptWith(ready);
}
var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
var planPath = Path.Combine(folder, "plan.json");
var schemaHash = Digest(JsonSerializer.Serialize(new { tableNames, foreignKeys }));
if (mode is "prepare" or "run")
{
    if (Directory.Exists(folder))
    {
        throw new InvalidOperationException("The backup folder must be new.");
    }
    Directory.CreateDirectory(folder);
    await using var maintenance = mode == "run" ? (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable) : null;
    var counts = new Dictionary<string, long>();
    if (maintenance != null)
    {
        await Execute("SET XACT_ABORT ON; DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource='Finance.AuthorizedBusinessReset',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; IF @result<0 THROW 51000,'Another reset is running.',1;", maintenance);
    }
    foreach (var table in tableNames)
    {
        counts[table] = Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM " + Quote(table) + (maintenance == null ? "" : " WITH (TABLOCKX,HOLDLOCK)"), maintenance));
    }
    Console.WriteLine(maintenance == null ? "Captured baseline." : "Maintenance locks acquired; writers cannot change the reset baseline.");
    var originalSettings = await SettingsSnapshot(false, maintenance);
    var expectedSettings = await SettingsSnapshot(true, maintenance);
    await File.WriteAllTextAsync(Path.Combine(folder, "settings-before.json"), JsonSerializer.Serialize(originalSettings, jsonOptions));
    await File.WriteAllTextAsync(Path.Combine(folder, "settings-expected.json"), JsonSerializer.Serialize(expectedSettings, jsonOptions));
    var backupPath = (string?)await Scalar("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))", maintenance);
    if (string.IsNullOrWhiteSpace(backupPath))
    {
        throw new InvalidOperationException("SQL Server backup directory is unavailable.");
    }
    var serverFile = Path.Combine(backupPath, "SparkFinance_before_business_reset_" + Guid.NewGuid().ToString("N") + ".bak");
    Console.WriteLine("Creating a unique full database backup before deletion.");
    // BACKUP cannot run inside a transaction. A second connection backs up while
    // the first connection retains table locks, without altering any data yet.
    await using var backupConnection = new SqlConnection(settings.ConnectionString);
    await backupConnection.OpenAsync();
    backupConnection.InfoMessage += (_, message) => Console.WriteLine(message.Message);
    await using (var backupCommand = new SqlCommand("BACKUP DATABASE [SparkFinance] TO DISK=@file WITH COPY_ONLY,CHECKSUM,STATS=10", backupConnection) { CommandTimeout = 0 })
    {
        backupCommand.Parameters.AddWithValue("@file", serverFile);
        await backupCommand.ExecuteNonQueryAsync();
    }
    Console.WriteLine("Verifying the database backup checksums.");
    await using (var verifyCommand = new SqlCommand("RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM", backupConnection) { CommandTimeout = 0 })
    {
        verifyCommand.Parameters.AddWithValue("@file", serverFile);
        await verifyCommand.ExecuteNonQueryAsync();
    }
    var plan = new ResetPlan(settings.InitialCatalog, DateTime.UtcNow, serverFile, true, schemaHash, counts,
        originalSettings.ToDictionary(pair => pair.Key, pair => Digest(pair.Value)), expectedSettings.ToDictionary(pair => pair.Key, pair => Digest(pair.Value)), deleteOrder.ToArray());
    await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan, jsonOptions));
    Console.WriteLine($"Backup verified. Plan prepared: clear {clear.Count} tables; preserve {keep.Count} setup/history-schema tables.");
    Console.WriteLine("Bank account setup is retained; its opening balance/date will become zero/unconfigured. Numbering formats are retained; transaction counters are cleared.");
    if (maintenance != null)
    {
        await maintenance.SaveAsync("ResetVerification");
        await ClearAndValidate(maintenance, plan);
        await maintenance.RollbackAsync("ResetVerification");
        await AssertSettings(plan.OriginalSettingsHashes, maintenance);
        foreach (var table in tableNames)
        {
            if (Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM " + Quote(table), maintenance)) != counts[table])
            {
                throw new InvalidOperationException("Rolled-back verification did not restore " + table);
            }
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "verification.json"), JsonSerializer.Serialize(new { verifiedAtUtc = DateTime.UtcNow, rolledBack = true, tablesCleared = clear.Count, settingsVerified = keep.Count }, jsonOptions));
        Console.WriteLine("Reset verification passed and rolled back; baseline and settings restored under the same maintenance locks.");
        await ClearAndValidate(maintenance, plan);
        await maintenance.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(folder, "applied.json"), JsonSerializer.Serialize(new { appliedAtUtc = DateTime.UtcNow, tablesCleared = clear.Count, removedRows = clear.Sum(table => plan.RowCounts[table]), settingsVerified = keep.Count, plan.BackupFile }, jsonOptions));
        Console.WriteLine("Reset committed. Transaction/history tables empty; setup verified unchanged except cleared bank opening balances.");
    }
    return;
}
var savedPlan = JsonSerializer.Deserialize<ResetPlan>(await File.ReadAllTextAsync(planPath)) ?? throw new InvalidOperationException("Invalid reset plan.");
if (!savedPlan.BackupVerified || savedPlan.Database != settings.InitialCatalog || savedPlan.SchemaHash != schemaHash ||
    !savedPlan.DeleteOrder.SequenceEqual(deleteOrder) || File.Exists(Path.Combine(folder, "applied.json")))
{
    throw new InvalidOperationException("The plan is not applicable to this database state.");
}
if (mode == "apply" && !File.Exists(Path.Combine(folder, "verification.json")))
{
    throw new InvalidOperationException("Run rolled-back verification before application.");
}
await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
try
{
    await Execute("SET XACT_ABORT ON; DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource='Finance.AuthorizedBusinessReset',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; IF @result<0 THROW 51000,'Another reset is running.',1;", transaction);
    foreach (var table in tableNames)
    {
        var count = Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM " + Quote(table) + " WITH (TABLOCKX,HOLDLOCK)", transaction));
        if (count != savedPlan.RowCounts[table])
        {
            throw new InvalidOperationException("Data changed after backup: " + table);
        }
    }
    await AssertSettings(savedPlan.OriginalSettingsHashes, transaction);
    foreach (var table in deleteOrder)
    {
        if (table == "audit.Events")
        {
            // TRUNCATE is transactional here and avoids logging millions of individual audit deletes.
            await Execute("TRUNCATE TABLE [audit].[Events]", transaction);
        }
        else
        {
            await Execute("DELETE FROM " + Quote(table), transaction);
        }
        Console.WriteLine((mode == "verify" ? "Verified clearing " : "Cleared ") + table);
    }
    await Execute("UPDATE [expenses].[BankAccounts] SET [OpeningBalance]=0,[OpeningBalanceDate]=NULL WHERE [OpeningBalance]<>0 OR [OpeningBalanceDate] IS NOT NULL", transaction);
    foreach (var table in clear)
    {
        if (Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM " + Quote(table), transaction)) != 0)
        {
            throw new InvalidOperationException("Transaction data remains: " + table);
        }
    }
    await AssertSettings(savedPlan.ExpectedSettingsHashes, transaction);
    var currentForeignKeys = await Rows("SELECT OBJECT_SCHEMA_NAME(parent_object_id)+'.'+OBJECT_NAME(parent_object_id) AS child,OBJECT_SCHEMA_NAME(referenced_object_id)+'.'+OBJECT_NAME(referenced_object_id) AS parent,name,is_disabled AS isDisabled,is_not_trusted AS isNotTrusted FROM sys.foreign_keys ORDER BY name", transaction);
    if (Digest(JsonSerializer.Serialize(new { tableNames, foreignKeys = currentForeignKeys })) != schemaHash)
    {
        throw new InvalidOperationException("Foreign-key definitions or trust changed.");
    }
    if (mode == "verify")
    {
        await transaction.RollbackAsync();
        await File.WriteAllTextAsync(Path.Combine(folder, "verification.json"), JsonSerializer.Serialize(new { verifiedAtUtc = DateTime.UtcNow, rolledBack = true, tablesCleared = clear.Count, settingsVerified = keep.Count }, jsonOptions));
        Console.WriteLine("Verification passed and rolled back. No deletion committed.");
    }
    else
    {
        await transaction.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(folder, "applied.json"), JsonSerializer.Serialize(new { appliedAtUtc = DateTime.UtcNow, tablesCleared = clear.Count, removedRows = clear.Sum(table => savedPlan.RowCounts[table]), settingsVerified = keep.Count, savedPlan.BackupFile }, jsonOptions));
        Console.WriteLine("Reset committed. All transaction/history tables are empty; preserved setup matches the verified baseline.");
    }
}
catch
{
    if (transaction.Connection != null)
    {
        await transaction.RollbackAsync();
    }
    throw;
}

string Quote(string name) => string.Join('.', name.Split('.').Select(part => "[" + part.Replace("]", "]]", StringComparison.Ordinal) + "]"));
string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
async Task Execute(string sql, SqlTransaction? transaction = null, params SqlParameter[] parameters)
{
    await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
    command.Parameters.AddRange(parameters);
    await command.ExecuteNonQueryAsync();
}
async Task<object?> Scalar(string sql, SqlTransaction? transaction = null)
{
    await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
    return await command.ExecuteScalarAsync();
}
async Task<List<Dictionary<string, object?>>> Rows(string sql, SqlTransaction? transaction = null)
{
    await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
    await using var reader = await command.ExecuteReaderAsync();
    var rows = new List<Dictionary<string, object?>>();
    while (await reader.ReadAsync())
    {
        var row = new Dictionary<string, object?>();
        for (var index = 0; index < reader.FieldCount; index++)
        {
            row[reader.GetName(index)] = reader.IsDBNull(index) ? null : reader.GetValue(index);
        }
        rows.Add(row);
    }
    return rows;
}
async Task<Dictionary<string, string>> SettingsSnapshot(bool zeroBankBalances, SqlTransaction? transaction = null)
{
    var result = new Dictionary<string, string>();
    foreach (var table in keep.Order())
    {
        var columns = await Rows("SELECT c.name FROM sys.columns c JOIN sys.types t ON t.user_type_id=c.user_type_id WHERE c.object_id=OBJECT_ID(N'" + table.Replace("'", "''", StringComparison.Ordinal) + "') AND c.is_computed=0 AND c.generated_always_type=0 AND t.name NOT IN ('timestamp','rowversion') ORDER BY c.column_id", transaction);
        var selections = columns.Select(row =>
        {
            var name = (string)row["name"]!;
            if (zeroBankBalances && table == "expenses.BankAccounts")
            {
                if (name == "OpeningBalance")
                {
                    return "CAST(0 AS decimal(18,4)) AS [OpeningBalance]";
                }
                if (name == "OpeningBalanceDate")
                {
                    return "CAST(NULL AS date) AS [OpeningBalanceDate]";
                }
            }
            return Quote(name);
        });
        await using var command = new SqlCommand("SELECT " + string.Join(',', selections) + " FROM " + Quote(table) + " FOR JSON PATH,INCLUDE_NULL_VALUES", connection, transaction) { CommandTimeout = 120 };
        var text = new StringBuilder();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                text.Append(reader.GetString(0));
            }
        }
        using var document = JsonDocument.Parse(text.Length == 0 ? "[]" : text.ToString());
        result[table] = "[" + string.Join(',', document.RootElement.EnumerateArray().Select(row => row.GetRawText()).Order(StringComparer.Ordinal)) + "]";
    }
    return result;
}
async Task AssertSettings(Dictionary<string, string> expected, SqlTransaction transaction)
{
    var actual = await SettingsSnapshot(false, transaction);
    foreach (var pair in expected)
    {
        if (Digest(actual[pair.Key]) != pair.Value)
        {
            throw new InvalidOperationException("Preserved setup changed: " + pair.Key);
        }
    }
}

async Task ClearAndValidate(SqlTransaction transaction, ResetPlan plan)
{
    foreach (var table in deleteOrder)
    {
        await Execute(table == "audit.Events" ? "TRUNCATE TABLE [audit].[Events]" : "DELETE FROM " + Quote(table), transaction);
    }
    await Execute("UPDATE [expenses].[BankAccounts] SET [OpeningBalance]=0,[OpeningBalanceDate]=NULL WHERE [OpeningBalance]<>0 OR [OpeningBalanceDate] IS NOT NULL", transaction);
    foreach (var table in clear)
    {
        if (Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM " + Quote(table), transaction)) != 0)
        {
            throw new InvalidOperationException("Transaction data remains: " + table);
        }
    }
    await AssertSettings(plan.ExpectedSettingsHashes, transaction);
    var currentForeignKeys = await Rows("SELECT OBJECT_SCHEMA_NAME(parent_object_id)+'.'+OBJECT_NAME(parent_object_id) AS child,OBJECT_SCHEMA_NAME(referenced_object_id)+'.'+OBJECT_NAME(referenced_object_id) AS parent,name,is_disabled AS isDisabled,is_not_trusted AS isNotTrusted FROM sys.foreign_keys ORDER BY name", transaction);
    if (Digest(JsonSerializer.Serialize(new { tableNames, foreignKeys = currentForeignKeys })) != schemaHash)
    {
        throw new InvalidOperationException("Foreign-key definitions or trust changed.");
    }
}

record ResetPlan(string Database, DateTime PreparedAtUtc, string BackupFile, bool BackupVerified, string SchemaHash,
    Dictionary<string, long> RowCounts, Dictionary<string, string> OriginalSettingsHashes, Dictionary<string, string> ExpectedSettingsHashes, string[] DeleteOrder);
