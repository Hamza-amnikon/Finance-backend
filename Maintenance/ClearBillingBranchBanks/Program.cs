using System.Data;
using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

if (!args.SequenceEqual(new[] { "--clear-both-confirmed" }))
{
    throw new ArgumentException("Explicit authorization to clear both billing branches' bank details is required.");
}
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationName = "FinanceAuthorizedBranchBankDetailsClear", ApplicationIntent = ApplicationIntent.ReadWrite, ConnectTimeout = 15
};
if (settings.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database.");
}
var bankFields = new HashSet<string>(StringComparer.Ordinal)
{
    "BankAccountName", "BankName", "BankAccountNumber", "BankIban", "BankSwiftCode"
};
var folder = Path.GetFullPath(Path.Combine("backups", "branch-bank-clear-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]));
Directory.CreateDirectory(folder);
await using var connection = new SqlConnection(settings.ConnectionString);
await connection.OpenAsync();
await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
try
{
    await Command("SET XACT_ABORT ON").ExecuteNonQueryAsync();
    var before = await Branches();
    if (before.Count != 2 || !before.Select(row => Convert.ToInt32(row["AccountingCompanyId"])).Order().SequenceEqual(new[] { 1, 2 }))
    {
        throw new InvalidOperationException("The billing branches differ from the two expected companies.");
    }
    if (Convert.ToInt64(await Command("SELECT COUNT_BIG(*) FROM expenses.BankAccounts WITH(HOLDLOCK)").ExecuteScalarAsync()) != 0)
    {
        throw new InvalidOperationException("Saved bank accounts have reappeared; inspect before changing branch details.");
    }
    await File.WriteAllTextAsync(Path.Combine(folder, "branches-before.json"), JsonSerializer.Serialize(before, new JsonSerializerOptions { WriteIndented = true }));
    var directory = (string?)await Command("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))").ExecuteScalarAsync();
    if (string.IsNullOrWhiteSpace(directory))
    {
        throw new InvalidOperationException("The database backup directory is unavailable.");
    }
    var serverBackup = Path.Combine(directory, "SparkFinance_before_branch_bank_clear_" + Guid.NewGuid().ToString("N") + ".bak");
    await using (var backupConnection = new SqlConnection(settings.ConnectionString))
    {
        await backupConnection.OpenAsync();
        Console.WriteLine("Backing up and verifying before clearing branch bank details.");
        foreach (var sql in new[] { "BACKUP DATABASE [SparkFinance] TO DISK=@file WITH COPY_ONLY,CHECKSUM", "RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM" })
        {
            await using var command = new SqlCommand(sql, backupConnection) { CommandTimeout = 0 };
            command.Parameters.AddWithValue("@file", serverBackup);
            await command.ExecuteNonQueryAsync();
        }
    }
    await transaction.SaveAsync("BankFieldsCheck");
    await ClearAndCheck();
    await transaction.RollbackAsync("BankFieldsCheck");
    await ClearAndCheck();
    await transaction.CommitAsync();
    var receiptPath = Path.Combine(folder, "applied.json");
    await File.WriteAllTextAsync(receiptPath, JsonSerializer.Serialize(new
    {
        clearedAtUtc = DateTime.UtcNow, branchIds = before.Select(row => Convert.ToInt32(row["Id"])), clearedFields = bankFields,
        bankDetailsRemaining = 0, bankAccountsRemaining = 0, nonBankBranchSettingsUnchanged = true,
        backupVerified = true, serverBackup
    }, new JsonSerializerOptions { WriteIndented = true }));
    Directory.CreateDirectory("tmp/data-reset");
    await File.WriteAllTextAsync("tmp/data-reset/branch-bank-clear-receipt-path.txt", receiptPath);
    Console.WriteLine("Cleared all five bank fields on both billing branches; all other branch settings verified unchanged. Saved bank accounts remain zero.");

    async Task ClearAndCheck()
    {
        await using var command = Command("UPDATE amnikon.Branches SET BankAccountName=N'',BankName=N'',BankAccountNumber=N'',BankIban=N'',BankSwiftCode=N'' WHERE Id IN(@first,@second)");
        command.Parameters.AddWithValue("@first", before[0]["Id"]);
        command.Parameters.AddWithValue("@second", before[1]["Id"]);
        if (await command.ExecuteNonQueryAsync() != 2)
        {
            throw new InvalidOperationException("Unexpected number of updated branches.");
        }
        var after = await Branches();
        if (after.Count != before.Count)
        {
            throw new InvalidOperationException("The branch count changed.");
        }
        for (var index = 0; index < before.Count; index++)
        {
            foreach (var field in before[index].Keys.Where(name => name != "RowVersion"))
            {
                var expected = bankFields.Contains(field) ? "" : before[index][field];
                if (JsonSerializer.Serialize(expected) != JsonSerializer.Serialize(after[index][field]))
                {
                    throw new InvalidOperationException("Branch field verification failed: " + field);
                }
            }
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

SqlCommand Command(string sql) => new(sql, connection, transaction) { CommandTimeout = 120 };
async Task<List<Dictionary<string, object?>>> Branches()
{
    await using var command = Command("SELECT * FROM amnikon.Branches WITH(TABLOCKX,HOLDLOCK) ORDER BY Id");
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
