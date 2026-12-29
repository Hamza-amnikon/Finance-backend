using System.Data;
using Microsoft.Data.SqlClient;

internal static class MaintenanceLockSelfTest
{
    public static async Task RunAsync()
    {
        var database = "FinanceResetLockTest_" + Guid.NewGuid().ToString("N");
        var backupFolder = Path.GetFullPath("backups");
        Directory.CreateDirectory(backupFolder);
        var backupFile = Path.Combine(backupFolder, database + ".bak");
        const string masterConnection = "Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True";
        await using var master = new SqlConnection(masterConnection);
        await master.OpenAsync();
        await new SqlCommand("CREATE DATABASE [" + database + "]", master).ExecuteNonQueryAsync();
        try
        {
            var settings = new SqlConnectionStringBuilder(masterConnection) { InitialCatalog = database };
            await using var source = new SqlConnection(settings.ConnectionString);
            await source.OpenAsync();
            await new SqlCommand("CREATE TABLE Items(Id int); INSERT Items VALUES(1); CREATE TABLE Settings(Id int,OpeningBalance decimal(18,4)); INSERT Settings VALUES(1,100);", source).ExecuteNonQueryAsync();
            await using var transaction = (SqlTransaction)await source.BeginTransactionAsync(IsolationLevel.Serializable);
            await new SqlCommand("SELECT COUNT(*) FROM Items WITH(TABLOCKX,HOLDLOCK); SELECT COUNT(*) FROM Settings WITH(TABLOCKX,HOLDLOCK)", source, transaction).ExecuteNonQueryAsync();
            await using var backup = new SqlConnection(settings.ConnectionString);
            await backup.OpenAsync();
            await using (var command = new SqlCommand("BACKUP DATABASE [" + database + "] TO DISK=@file WITH COPY_ONLY,CHECKSUM", backup) { CommandTimeout = 30 })
            {
                command.Parameters.AddWithValue("@file", backupFile);
                await command.ExecuteNonQueryAsync();
            }
            await using (var command = new SqlCommand("RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM", backup) { CommandTimeout = 30 })
            {
                command.Parameters.AddWithValue("@file", backupFile);
                await command.ExecuteNonQueryAsync();
            }
            await transaction.SaveAsync("test");
            await new SqlCommand("TRUNCATE TABLE Items", source, transaction).ExecuteNonQueryAsync();
            await transaction.RollbackAsync("test");
            await transaction.SaveAsync("balance");
            await new SqlCommand("UPDATE Settings SET OpeningBalance=0", source, transaction).ExecuteNonQueryAsync();
            var actualJson = (string)(await new SqlCommand("SELECT OpeningBalance FROM Settings FOR JSON PATH", source, transaction).ExecuteScalarAsync())!;
            var expectedJson = (string)(await new SqlCommand("SELECT CAST(0 AS decimal(18,4)) AS OpeningBalance FROM Settings FOR JSON PATH", source, transaction).ExecuteScalarAsync())!;
            if (actualJson != expectedJson)
            {
                throw new InvalidOperationException("Bank balance precision comparison differs from stored values.");
            }
            await transaction.RollbackAsync("balance");
            var restored = await new SqlCommand("SELECT COUNT(*) FROM Items", source, transaction).ExecuteScalarAsync();
            var preserved = await new SqlCommand("SELECT COUNT(*) FROM Settings", source, transaction).ExecuteScalarAsync();
            if (Convert.ToInt32(restored) != 1 || Convert.ToInt32(preserved) != 1)
            {
                throw new InvalidOperationException("Maintenance savepoint did not preserve the fixture.");
            }
            await transaction.RollbackAsync();
            Console.WriteLine("PASS: Backup and checksum verification with another connection while table locks are held; transactional truncation rolls back; settings preserved.");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await new SqlCommand("ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]", master).ExecuteNonQueryAsync();
        }
    }
}
