using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

// Read-only inventory only. This utility contains no deletion or reset commands.
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationIntent = ApplicationIntent.ReadOnly,
    ApplicationName = "FinanceReadOnlyResetInventory",
    ConnectTimeout = 10
};
if (settings.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database; inventory stopped.");
}
await using var connection = new SqlConnection(settings.ConnectionString);
await connection.OpenAsync();
async Task<List<Dictionary<string, object?>>> Read(string query)
{
    await using var command = new SqlCommand(query, connection) { CommandTimeout = 60 };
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
if (args.SequenceEqual(new[] { "--verify-selected-users-deleted" }))
{
    var state = await Read("""
        SELECT
            (SELECT COUNT(*) FROM security.Users WHERE Name IN(N'Mohammed Sahil Waris Ali',N'Noor Mohamad')) AS deletedUsersRemaining,
            (SELECT COUNT(*) FROM security.Users WHERE Name=N'Turbhe Test User' AND IsActive=1) AS activeTurbheUsers,
            (SELECT COUNT(*) FROM security.Users) AS remainingUsers,
            (SELECT COUNT(*) FROM security.Roles) AS roles,
            (SELECT COUNT(*) FROM security.Permissions) AS permissionPages,
            (SELECT COUNT(*) FROM security.RolePermissions) AS companyGrants
        """);
    Console.WriteLine(JsonSerializer.Serialize(state));
    if (Convert.ToInt32(state.Single()["deletedUsersRemaining"]) != 0 || Convert.ToInt32(state.Single()["activeTurbheUsers"]) != 1)
    {
        Environment.ExitCode = 1;
    }
    return;
}
if (args.SequenceEqual(new[] { "--access-directory" }))
{
    var users = await Read("SELECT u.UserId,u.Name,u.RoleId,r.Role,u.IsActive FROM security.Users u JOIN security.Roles r ON r.RoleId=u.RoleId ORDER BY u.Name");
    var roles = await Read("SELECT r.RoleId,r.Role,r.Status,COUNT(u.UserId) AS assignedUsers FROM security.Roles r LEFT JOIN security.Users u ON u.RoleId=r.RoleId GROUP BY r.RoleId,r.Role,r.Status ORDER BY r.RoleId");
    Directory.CreateDirectory("tmp/data-reset");
    await File.WriteAllTextAsync("tmp/data-reset/access-directory-before-request.json", JsonSerializer.Serialize(new { users, roles }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(new { users = users.Select(row => new { name = row["Name"], role = row["Role"], active = row["IsActive"] }), roles }));
    return;
}
if (args.SequenceEqual(new[] { "--bank-account-count" }))
{
    var bankCount = await Read("SELECT (SELECT COUNT_BIG(*) FROM expenses.BankAccounts) AS remainingBankAccounts,(SELECT COUNT_BIG(*) FROM amnikon.Branches) AS billingBranches,(SELECT COUNT_BIG(*) FROM amnikon.Branches WHERE BankAccountName<>N'' OR BankName<>N'' OR BankAccountNumber<>N'' OR BankIban<>N'' OR BankSwiftCode<>N'') AS branchesWithBankDetails");
    Console.WriteLine(JsonSerializer.Serialize(bankCount));
    return;
}
if (args.SequenceEqual(new[] { "--reset-status" }))
{
    var folder = (await File.ReadAllTextAsync("tmp/data-reset/current-backup-folder.txt")).Trim();
    using var plan = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "plan.json")));
    if (!File.Exists(Path.Combine(folder, "applied.json")))
    {
        throw new InvalidOperationException("No committed reset receipt exists.");
    }
    string Quote(string name) => string.Join('.', name.Split('.').Select(part => "[" + part.Replace("]", "]]", StringComparison.Ordinal) + "]"));
    var counts = new Dictionary<string, long>();
    foreach (var item in plan.RootElement.GetProperty("DeleteOrder").EnumerateArray())
    {
        var table = item.GetString()!;
        var count = await Read("SELECT COUNT_BIG(*) AS total FROM " + Quote(table));
        counts[table] = Convert.ToInt64(count.Single()["total"]);
    }
    var changedSettings = new List<string>();
    var refreshedExchangeRateFields = new HashSet<string>();
    foreach (var item in plan.RootElement.GetProperty("ExpectedSettingsHashes").EnumerateObject())
    {
        var preservedColumns = await Read("SELECT c.name FROM sys.columns c JOIN sys.types t ON t.user_type_id=c.user_type_id WHERE c.object_id=OBJECT_ID(N'" + item.Name.Replace("'", "''", StringComparison.Ordinal) + "') AND c.is_computed=0 AND c.generated_always_type=0 AND t.name NOT IN ('timestamp','rowversion') ORDER BY c.column_id");
        await using var command = new SqlCommand("SELECT " + string.Join(',', preservedColumns.Select(row => Quote((string)row["name"]!))) + " FROM " + Quote(item.Name) + " FOR JSON PATH,INCLUDE_NULL_VALUES", connection) { CommandTimeout = 60 };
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
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        if (hash != item.Value.GetString())
        {
            changedSettings.Add(item.Name);
            if (item.Name == "finance.DailyExchangeRates")
            {
                using var expectedFile = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "settings-expected.json")));
                using var expectedRows = JsonDocument.Parse(expectedFile.RootElement.GetProperty(item.Name).GetString()!);
                var originalById = expectedRows.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("Id").GetInt32());
                foreach (var row in document.RootElement.EnumerateArray())
                {
                    if (!originalById.TryGetValue(row.GetProperty("Id").GetInt32(), out var original))
                    {
                        refreshedExchangeRateFields.Add("New rate row");
                        continue;
                    }
                    foreach (var property in row.EnumerateObject())
                    {
                        if (property.Value.GetRawText() != original.GetProperty(property.Name).GetRawText())
                        {
                            refreshedExchangeRateFields.Add(property.Name);
                        }
                    }
                }
            }
        }
    }
    var businessEmpty = counts.Where(pair => pair.Key is not ("audit.Events" or "finance.ExchangeRateChecks")).All(pair => pair.Value == 0);
    var report = new { checkedAtUtc = DateTime.UtcNow, businessEmpty, settingsUnchanged = changedSettings.Count == 0,
        coreSettingsUnchanged = changedSettings.All(table => table == "finance.DailyExchangeRates"), changedSettings, refreshedExchangeRateFields, counts };
    await File.WriteAllTextAsync("tmp/data-reset/post-reset-status.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(report));
    if (!businessEmpty || changedSettings.Count > 0)
    {
        Environment.ExitCode = 1;
    }
    return;
}
if (args.SequenceEqual(new[] { "--backup-status" }))
{
    var progress = await Read("SELECT command,percent_complete AS percentComplete,total_elapsed_time AS elapsedMilliseconds,estimated_completion_time AS remainingMilliseconds,wait_type AS waitType FROM sys.dm_exec_requests WHERE command LIKE 'BACKUP%' OR command LIKE 'RESTORE%'");
    Console.WriteLine(JsonSerializer.Serialize(progress));
    return;
}
if (args.SequenceEqual(new[] { "--activity-status" }))
{
    var sessions = await Read("SELECT session_id AS id,program_name AS program,host_process_id AS processId,status FROM sys.dm_exec_sessions WHERE is_user_process=1 AND database_id=DB_ID() AND session_id<>@@SPID");
    var audit = await Read("SELECT TOP(8) Id,AtUtc,Service,EntityType,Action,ActorKind FROM audit.Events ORDER BY Id DESC");
    Console.WriteLine(JsonSerializer.Serialize(new { sessions, audit }));
    return;
}
var tables = await Read("""
    SELECT s.name AS [schema], t.name AS [table], t.object_id AS objectId,
        t.temporal_type AS temporalType, SUM(CASE WHEN p.index_id IN (0,1) THEN p.rows ELSE 0 END) AS [rows]
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
    LEFT JOIN sys.partitions p ON p.object_id=t.object_id
    WHERE t.is_ms_shipped=0 GROUP BY s.name,t.name,t.object_id,t.temporal_type ORDER BY s.name,t.name
    """);
var foreignKeys = await Read("""
    SELECT f.name, OBJECT_SCHEMA_NAME(f.parent_object_id) AS childSchema, OBJECT_NAME(f.parent_object_id) AS childTable,
        OBJECT_SCHEMA_NAME(f.referenced_object_id) AS parentSchema, OBJECT_NAME(f.referenced_object_id) AS parentTable,
        f.delete_referential_action_desc AS deleteAction, f.is_disabled AS isDisabled, f.is_not_trusted AS isNotTrusted,
        COL_NAME(c.parent_object_id,c.parent_column_id) AS childColumn,
        COL_NAME(c.referenced_object_id,c.referenced_column_id) AS parentColumn
    FROM sys.foreign_keys f JOIN sys.foreign_key_columns c ON c.constraint_object_id=f.object_id
    ORDER BY childSchema,childTable,f.name,c.constraint_column_id
    """);
var columns = await Read("""
    SELECT s.name AS [schema],t.name AS [table],c.name AS [column],ty.name AS [type],c.is_identity AS isIdentity,
        c.is_computed AS isComputed,c.is_nullable AS isNullable,c.generated_always_type AS generatedAlwaysType
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
    JOIN sys.types ty ON c.user_type_id=ty.user_type_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name,c.column_id
    """);
var triggers = await Read("""
    SELECT OBJECT_SCHEMA_NAME(parent_id) AS [schema],OBJECT_NAME(parent_id) AS [table],name,is_disabled AS isDisabled,
        OBJECT_DEFINITION(object_id) AS definition FROM sys.triggers WHERE parent_class=1
    """);
var backupCapability = await Read("""
    SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','BACKUP DATABASE') AS canBackupDatabase,
        CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath')) AS serverBackupPath,
        DATABASEPROPERTYEX(DB_NAME(),'Recovery') AS recoveryModel
    """);
Directory.CreateDirectory("tmp/data-reset");
await File.WriteAllTextAsync("tmp/data-reset/inventory.json", JsonSerializer.Serialize(new
{
    database = settings.InitialCatalog, capturedAtUtc = DateTime.UtcNow, tables, foreignKeys, columns, triggers, backupCapability
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Read-only inventory saved: {tables.Count} tables, {foreignKeys.Count} foreign-key columns, {triggers.Count} triggers.");
foreach (var table in tables)
{
    Console.WriteLine($"{table["schema"]}.{table["table"]}: {table["rows"]} rows");
}
