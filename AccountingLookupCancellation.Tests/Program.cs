using System.Reflection;
using AccountingService.API.Data;
using AccountingService.API.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Http;

using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
await AccountLookupChecks.RunAsync(
    CreateSqlException(0),
    CreateSqlException(-2),
    CreateSqlException(208),
    CreateSqlException(3980, 0),
    CreateSqlException(0, -2),
    cancelled.Token);

if (args.Contains("--sql"))
{
    // Read-only probe: no test records are written to the existing database.
    var connectionString = Environment.GetEnvironmentVariable("FINANCE_CANCELLATION_TEST_CONNECTION")
        ?? throw new InvalidOperationException("SQL probe connection was not supplied.");
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
    await using var command = connection.CreateCommand();
    command.CommandText = "WAITFOR DELAY '00:00:05'; SELECT 1;";
    var observedCancellation = false;
    try
    {
        await command.ExecuteScalarAsync(cancellation.Token);
    }
    catch (Exception exception) when (RequestCancellation.IsCancellation(exception, cancellation.Token))
    {
        observedCancellation = true;
    }
    if (!observedCancellation)
    {
        throw new InvalidOperationException("SQL cancellation was not recognized.");
    }
    Console.WriteLine("PASS: Real cancelled SQL commands are recognized as request cancellation.");
    await using var recovery = connection.CreateCommand();
    recovery.CommandText = "SELECT 1;";
    if (Convert.ToInt32(await recovery.ExecuteScalarAsync()) != 1)
    {
        throw new InvalidOperationException("SQL connection did not recover after cancellation.");
    }
    Console.WriteLine("PASS: The SQL connection accepts a successful query after cancellation.");
    await using var database = new AccountingDbContext(new DbContextOptionsBuilder<AccountingDbContext>()
        .UseSqlServer(connectionString).Options);
    var companies = await new AccountRepository(database).GetCompaniesAsync(CancellationToken.None);
    Console.WriteLine("PASS: The actual accounting company lookup succeeds after cancellation (" + companies.Count + " companies).");
}
Console.WriteLine("Accounting company lookup cancellation checks passed.");

static SqlException CreateSqlException(params int[] numbers)
{
    var constructor = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
        .Single(value => value.GetParameters().Length == 9 && value.GetParameters()[7].ParameterType == typeof(int));
    var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), true)!;
    foreach (var number in numbers)
    {
        var error = (SqlError)constructor.Invoke(new object?[]
        {
            number, (byte)0, (byte)11, "Test server", "Test SQL error", "Test procedure", 1, 0, null
        });
        typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(errors, [error]);
    }
    var factory = typeof(SqlException).GetMethod("CreateException", BindingFlags.NonPublic | BindingFlags.Static,
        null, [typeof(SqlErrorCollection), typeof(string)], null)!;
    return (SqlException)factory.Invoke(null, [errors, "16.0"])!;
}
