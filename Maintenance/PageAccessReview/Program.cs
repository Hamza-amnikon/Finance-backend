using System.Text.Json;
using AccountingService.API.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoleService.API.Data;
using RoleService.API.Repositories;

// Read-only snapshot of page grants. No sessions, users, roles or grants are changed.
var configuration = new ConfigurationBuilder()
    .SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AccountingService.API"))
    .AddJsonFile("appsettings.json")
    .AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(AccountingDbContext).Assembly)
    .AddEnvironmentVariables()
    .Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ConnectTimeout = 10,
    ApplicationIntent = ApplicationIntent.ReadOnly
};
await using var database = new RoleDbContext(new DbContextOptionsBuilder<RoleDbContext>()
    .UseSqlServer(connection.ConnectionString, options => options.CommandTimeout(20)).Options);
var roles = await database.Roles.AsNoTracking().OrderBy(role => role.RoleId)
    .Select(role => new { role.RoleId, role.Role, role.Status }).ToListAsync();
var users = await database.Users.AsNoTracking().OrderBy(user => user.UserId)
    .Select(user => new { user.UserId, user.RoleId, user.IsActive }).ToListAsync();
var repository = new UserPagePermissionRepository(database);
var permissions = new Dictionary<int, object>();
foreach (var role in roles)
{
    permissions[role.RoleId] = await repository.GetByRoleIdAsync(role.RoleId, default);
}
await using var sql = new SqlConnection(connection.ConnectionString);
await sql.OpenAsync();
async Task<List<Dictionary<string, object?>>> ReadAsync(string query)
{
    await using var command = sql.CreateCommand();
    command.CommandText = query;
    command.CommandTimeout = 20;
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
var catalog = await ReadAsync("SELECT PermissionId, PermissionCode, Module, PageName, Route, Status FROM security.Permissions ORDER BY PermissionId");
var grants = await ReadAsync("SELECT RoleId, PermissionId, CompanyId, CanView, CanCreate, CanEdit, CanDelete, CanApprove, CanExport, CanCancel, CanIssue, CanPost, CanVoid, CanReverse, CanReconcile FROM security.RolePermissions ORDER BY RoleId, PermissionId, CompanyId");
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = true
};
Directory.CreateDirectory("tmp/code-review");
await File.WriteAllTextAsync("tmp/code-review/page-access-snapshot.json",
    JsonSerializer.Serialize(new { roles, users, catalog, grants, permissions }, options));
Console.WriteLine($"Read-only snapshot: {roles.Count} roles, {users.Count} users, {catalog.Count} permission pages, {grants.Count} company grants.");
