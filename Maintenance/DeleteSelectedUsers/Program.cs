using System.Data;
using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

if (!args.SequenceEqual(new[] { "--delete-sahil-and-noor-keep-turbhe" }))
{
    throw new ArgumentException("Explicit authorization for the two selected users, preserving Turbhe, is required.");
}
var targetNames = new[] { "Mohammed Sahil Waris Ali", "Noor Mohamad" };
using var directory = JsonDocument.Parse(await File.ReadAllTextAsync("tmp/data-reset/access-directory-before-request.json"));
var selected = directory.RootElement.GetProperty("users").EnumerateArray()
    .Where(user => targetNames.Contains(user.GetProperty("Name").GetString(), StringComparer.Ordinal)).ToArray();
if (selected.Length != 2 || selected.Select(user => user.GetProperty("Name").GetString()).Distinct().Count() != 2)
{
    throw new InvalidOperationException("The selected users are not uniquely identified in the read-only directory.");
}
var targetIds = selected.Select(user => user.GetProperty("UserId").GetGuid()).ToArray();
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly).AddEnvironmentVariables().Build();
var settings = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationName = "FinanceAuthorizedSelectedUserDeletion", ApplicationIntent = ApplicationIntent.ReadWrite, ConnectTimeout = 15
};
if (settings.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database.");
}
var folder = Path.GetFullPath(Path.Combine("backups", "selected-users-delete-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]));
Directory.CreateDirectory(folder);
await using var connection = new SqlConnection(settings.ConnectionString);
await connection.OpenAsync();
await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
try
{
    await Command("SET XACT_ABORT ON").ExecuteNonQueryAsync();
    var before = await Users();
    foreach (var user in selected)
    {
        var id = user.GetProperty("UserId").GetGuid();
        var row = before.SingleOrDefault(row => (Guid)row["UserId"]! == id);
        if (row == null || (string)row["Name"]! != user.GetProperty("Name").GetString() ||
            Convert.ToInt32(row["RoleId"]) != user.GetProperty("RoleId").GetInt32())
        {
            throw new InvalidOperationException("A selected user changed since the directory review.");
        }
    }
    var turbhe = before.SingleOrDefault(row => (string)row["Name"]! == "Turbhe Test User")
        ?? throw new InvalidOperationException("The protected Turbhe user could not be verified.");
    if (targetIds.Contains((Guid)turbhe["UserId"]!))
    {
        throw new InvalidOperationException("The protected Turbhe user cannot be deleted.");
    }
    var references = Convert.ToInt32(await Command("SELECT COUNT(*) FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID('security.Users')").ExecuteScalarAsync());
    if (references != 0)
    {
        throw new InvalidOperationException("User dependencies require additional review before deletion.");
    }
    var rolesBefore = await Rows("SELECT * FROM security.Roles WITH(HOLDLOCK) ORDER BY RoleId");
    var grantsBefore = await Rows("SELECT * FROM security.RolePermissions WITH(HOLDLOCK) ORDER BY RoleId,PermissionId,CompanyId");
    var permissionsBefore = await Rows("SELECT * FROM security.Permissions WITH(HOLDLOCK) ORDER BY PermissionId");
    var adminRoleIds = rolesBefore.Where(row => (string)row["Role"]! == "Admin").Select(row => Convert.ToInt32(row["RoleId"])).ToArray();
    if (before.Where(row => targetIds.Contains((Guid)row["UserId"]!)).Any(row => adminRoleIds.Contains(Convert.ToInt32(row["RoleId"]))))
    {
        throw new InvalidOperationException("An administrator cannot be removed by this selected-user operation.");
    }
    await File.WriteAllTextAsync(Path.Combine(folder, "access-before.json"), JsonSerializer.Serialize(new
    {
        users = before, roles = rolesBefore, grants = grantsBefore, permissions = permissionsBefore
    }, new JsonSerializerOptions { WriteIndented = true }));
    var serverDirectory = (string?)await Command("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))").ExecuteScalarAsync();
    if (string.IsNullOrWhiteSpace(serverDirectory))
    {
        throw new InvalidOperationException("The database backup directory is unavailable.");
    }
    var serverBackup = Path.Combine(serverDirectory, "SparkFinance_before_selected_user_deletion_" + Guid.NewGuid().ToString("N") + ".bak");
    await using (var backupConnection = new SqlConnection(settings.ConnectionString))
    {
        await backupConnection.OpenAsync();
        Console.WriteLine("Creating and verifying the backup before deleting the two selected users.");
        foreach (var sql in new[] { "BACKUP DATABASE [SparkFinance] TO DISK=@file WITH COPY_ONLY,CHECKSUM", "RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM" })
        {
            await using var command = new SqlCommand(sql, backupConnection) { CommandTimeout = 0 };
            command.Parameters.AddWithValue("@file", serverBackup);
            await command.ExecuteNonQueryAsync();
        }
    }
    await transaction.SaveAsync("SelectedDeletionCheck");
    await DeleteAndCheck();
    await transaction.RollbackAsync("SelectedDeletionCheck");
    if (JsonSerializer.Serialize(await Users()) != JsonSerializer.Serialize(before))
    {
        throw new InvalidOperationException("Rolled-back verification did not restore the exact user baseline.");
    }
    await DeleteAndCheck();
    await transaction.CommitAsync();
    var receiptPath = Path.Combine(folder, "applied.json");
    await File.WriteAllTextAsync(receiptPath, JsonSerializer.Serialize(new
    {
        deletedAtUtc = DateTime.UtcNow, deletedUsers = targetNames, preservedUser = "Turbhe Test User",
        remainingUsers = before.Count - 2, sharedRolesAndPermissionsUnchanged = true, backupVerified = true, serverBackup
    }, new JsonSerializerOptions { WriteIndented = true }));
    await File.WriteAllTextAsync("tmp/data-reset/selected-users-deletion-receipt-path.txt", receiptPath);
    Console.WriteLine("Deleted Mohammed Sahil Waris Ali and Noor Mohamad. Turbhe and all other users, shared roles and permissions are unchanged.");

    async Task DeleteAndCheck()
    {
        await using var command = Command("DELETE FROM security.Users WHERE UserId IN(@first,@second) AND Name IN(@firstName,@secondName)");
        command.Parameters.AddWithValue("@first", targetIds[0]);
        command.Parameters.AddWithValue("@second", targetIds[1]);
        command.Parameters.AddWithValue("@firstName", targetNames[0]);
        command.Parameters.AddWithValue("@secondName", targetNames[1]);
        if (await command.ExecuteNonQueryAsync() != 2)
        {
            throw new InvalidOperationException("Unexpected number of deleted users.");
        }
        var expected = before.Where(row => !targetIds.Contains((Guid)row["UserId"]!)).ToList();
        var after = await Users();
        if (JsonSerializer.Serialize(expected) != JsonSerializer.Serialize(after) ||
            !after.Any(row => Convert.ToBoolean(row["IsActive"]) && adminRoleIds.Contains(Convert.ToInt32(row["RoleId"]))) ||
            JsonSerializer.Serialize(rolesBefore) != JsonSerializer.Serialize(await Rows("SELECT * FROM security.Roles ORDER BY RoleId")) ||
            JsonSerializer.Serialize(grantsBefore) != JsonSerializer.Serialize(await Rows("SELECT * FROM security.RolePermissions ORDER BY RoleId,PermissionId,CompanyId")) ||
            JsonSerializer.Serialize(permissionsBefore) != JsonSerializer.Serialize(await Rows("SELECT * FROM security.Permissions ORDER BY PermissionId")))
        {
            throw new InvalidOperationException("Protected users, roles or permissions changed. Deletion rolled back.");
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
Task<List<Dictionary<string, object?>>> Users() => Rows("SELECT * FROM security.Users WITH(TABLOCKX,HOLDLOCK) ORDER BY UserId");
async Task<List<Dictionary<string, object?>>> Rows(string sql)
{
    await using var command = Command(sql);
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
