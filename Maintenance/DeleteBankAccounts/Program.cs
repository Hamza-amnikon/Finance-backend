using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

if (!args.SequenceEqual(new[] { "--delete-both-confirmed" }))
{
    throw new ArgumentException("Explicit authorization for both existing bank accounts is required.");
}
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationName = "FinanceAuthorizedBankAccountDeletion", ApplicationIntent = ApplicationIntent.ReadWrite, ConnectTimeout = 15
};
if (settings.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database.");
}
var folder = Path.GetFullPath(Path.Combine("backups", "bank-accounts-delete-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]));
Directory.CreateDirectory(folder);
await using var connection = new SqlConnection(settings.ConnectionString);
await connection.OpenAsync();
await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
try
{
    await Command("SET XACT_ABORT ON").ExecuteNonQueryAsync();
    var accounts = await Rows("SELECT * FROM expenses.BankAccounts WITH(TABLOCKX,HOLDLOCK) ORDER BY Id");
    if (accounts.Count != 2 || !accounts.Select(row => Convert.ToInt32(row["Id"])).SequenceEqual(new[] { 1, 2 }) ||
        Convert.ToInt32(accounts[0]["CompanyId"]) != 1 || Convert.ToInt32(accounts[1]["CompanyId"]) != 2 ||
        (string)accounts[0]["Currency"]! != "AED" || (string)accounts[1]["Currency"]! != "INR")
    {
        throw new InvalidOperationException("The current bank accounts differ from the two confirmed accounts.");
    }
    var references = await Rows("""
        SELECT fk.name,OBJECT_SCHEMA_NAME(fk.parent_object_id)+'.'+OBJECT_NAME(fk.parent_object_id) AS childTable,
            COL_NAME(c.parent_object_id,c.parent_column_id) AS childColumn,
            COL_NAME(c.referenced_object_id,c.referenced_column_id) AS parentColumn
        FROM sys.foreign_keys fk JOIN sys.foreign_key_columns c ON c.constraint_object_id=fk.object_id
        WHERE fk.referenced_object_id=OBJECT_ID('expenses.BankAccounts') ORDER BY fk.name,c.constraint_column_id
        """);
    foreach (var reference in references.GroupBy(row => (string)row["name"]!))
    {
        var table = (string)reference.First()["childTable"]!;
        var join = string.Join(" AND ", reference.Select(row => "c." + Quote((string)row["childColumn"]!) + "=b." + Quote((string)row["parentColumn"]!)));
        var count = Convert.ToInt64(await Command("SELECT COUNT_BIG(*) FROM " + Quote(table) + " c JOIN expenses.BankAccounts b ON " + join + " WHERE b.Id IN(1,2)").ExecuteScalarAsync());
        if (count != 0)
        {
            throw new InvalidOperationException("Bank accounts still have references in " + table + ". No account was deleted.");
        }
    }
    var previousFolder = (await File.ReadAllTextAsync("tmp/data-reset/current-backup-folder.txt")).Trim();
    using var previousPlan = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(previousFolder, "plan.json")));
    var protectedTables = previousPlan.RootElement.GetProperty("ExpectedSettingsHashes").EnumerateObject().Select(row => row.Name)
        .Where(name => name is not ("expenses.BankAccounts" or "finance.DailyExchangeRates")).Order().ToArray();
    var before = await Fingerprints(protectedTables);
    await File.WriteAllTextAsync(Path.Combine(folder, "bank-accounts-before.json"), JsonSerializer.Serialize(accounts, new JsonSerializerOptions { WriteIndented = true }));
    await File.WriteAllTextAsync(Path.Combine(folder, "protected-settings-hashes.json"), JsonSerializer.Serialize(before, new JsonSerializerOptions { WriteIndented = true }));
    var serverDirectory = (string?)await Command("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))").ExecuteScalarAsync();
    if (string.IsNullOrWhiteSpace(serverDirectory))
    {
        throw new InvalidOperationException("SQL Server backup directory is unavailable.");
    }
    var serverBackup = Path.Combine(serverDirectory, "SparkFinance_before_bank_accounts_delete_" + Guid.NewGuid().ToString("N") + ".bak");
    await using (var backupConnection = new SqlConnection(settings.ConnectionString))
    {
        await backupConnection.OpenAsync();
        Console.WriteLine("Creating and verifying the database backup before deleting the two accounts.");
        foreach (var statement in new[] { "BACKUP DATABASE [SparkFinance] TO DISK=@file WITH COPY_ONLY,CHECKSUM", "RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM" })
        {
            await using var backup = new SqlCommand(statement, backupConnection) { CommandTimeout = 0 };
            backup.Parameters.AddWithValue("@file", serverBackup);
            await backup.ExecuteNonQueryAsync();
        }
    }
    Console.WriteLine("Backup verified; transaction reference checks passed.");
    await transaction.SaveAsync("DeletionCheck");
    await DeleteAndCheck();
    await transaction.RollbackAsync("DeletionCheck");
    if (Convert.ToInt64(await Command("SELECT COUNT_BIG(*) FROM expenses.BankAccounts").ExecuteScalarAsync()) != 2)
    {
        throw new InvalidOperationException("Rollback check did not restore both accounts.");
    }
    await DeleteAndCheck();
    await transaction.CommitAsync();
    await File.WriteAllTextAsync(Path.Combine(folder, "applied.json"), JsonSerializer.Serialize(new
    {
        deletedAtUtc = DateTime.UtcNow, deletedAccountIds = new[] { 1, 2 }, remainingAccounts = 0,
        preservedSetupTables = protectedTables.Length, backupVerified = true, serverBackup
    }, new JsonSerializerOptions { WriteIndented = true }));
    Directory.CreateDirectory("tmp/data-reset");
    await File.WriteAllTextAsync("tmp/data-reset/bank-account-deletion-receipt-path.txt", Path.Combine(folder, "applied.json"));
    Console.WriteLine("Deleted both bank accounts. Other setup, Chart of Accounts and role permissions were verified unchanged.");

    async Task DeleteAndCheck()
    {
        var deleted = await Command("DELETE FROM expenses.BankAccounts WHERE Id IN(1,2)").ExecuteNonQueryAsync();
        if (deleted != 2 || Convert.ToInt64(await Command("SELECT COUNT_BIG(*) FROM expenses.BankAccounts").ExecuteScalarAsync()) != 0)
        {
            throw new InvalidOperationException("Bank account deletion verification failed.");
        }
        var after = await Fingerprints(protectedTables);
        if (before.Any(pair => after[pair.Key] != pair.Value))
        {
            throw new InvalidOperationException("Unrelated setup changed; deletion rolled back.");
        }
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
SqlCommand Command(string statement) => new(statement, connection, transaction) { CommandTimeout = 120 };
async Task<List<Dictionary<string, object?>>> Rows(string statement)
{
    await using var command = Command(statement);
    await using var reader = await command.ExecuteReaderAsync();
    var result = new List<Dictionary<string, object?>>();
    while (await reader.ReadAsync())
    {
        var row = new Dictionary<string, object?>();
        for (var index = 0; index < reader.FieldCount; index++)
        {
            row[reader.GetName(index)] = reader.IsDBNull(index) ? null : reader.GetValue(index);
        }
        result.Add(row);
    }
    return result;
}
async Task<Dictionary<string, string>> Fingerprints(string[] tables)
{
    var hashes = new Dictionary<string, string>();
    foreach (var table in tables)
    {
        var columns = await Rows("SELECT c.name FROM sys.columns c JOIN sys.types t ON c.user_type_id=t.user_type_id WHERE c.object_id=OBJECT_ID(N'" + table.Replace("'", "''", StringComparison.Ordinal) + "') AND c.is_computed=0 AND c.generated_always_type=0 AND t.name NOT IN('timestamp','rowversion') ORDER BY c.column_id");
        await using var command = Command("SELECT " + string.Join(',', columns.Select(column => Quote((string)column["name"]!))) + " FROM " + Quote(table) + " FOR JSON PATH,INCLUDE_NULL_VALUES");
        var text = new StringBuilder();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                text.Append(reader.GetString(0));
            }
        }
        using var document = JsonDocument.Parse(text.Length == 0 ? "[]" : text.ToString());
        var canonical = "[" + string.Join(',', document.RootElement.EnumerateArray().Select(row => row.GetRawText()).Order(StringComparer.Ordinal)) + "]";
        hashes[table] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
    return hashes;
}
