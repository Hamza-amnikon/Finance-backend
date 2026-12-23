using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using SalesInvoiceService.API.Data;
var config = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "SalesInvoiceService.API")).AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true).AddUserSecrets(typeof(SalesInvoiceDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection")) { ConnectTimeout = 8 };
await using var sql = new SqlConnection(connection.ConnectionString);
await sql.OpenAsync();
await using var command = sql.CreateCommand();
command.CommandTimeout = 15;
command.CommandText = """
SELECT s.Id AS LineId,s.LineNumber,s.TransactionDate,s.Direction,s.Amount,s.Reference,s.Description,s.MatchedBankTransactionId AS BankTransactionId
FROM banking.BankStatementLines s WHERE s.BankReconciliationId=1 ORDER BY s.LineNumber;
SELECT t.Id,t.TransactionDate,t.Direction,t.Amount,t.Reference,t.Description,t.ReversalOfTransactionId FROM banking.BankTransactions t
WHERE t.BankAccountId=2 AND t.Status='Posted' AND t.TransactionDate BETWEEN '20260402' AND '20261130'
AND NOT EXISTS(SELECT 1 FROM banking.BankStatementLines s WHERE s.MatchedBankTransactionId=t.Id) ORDER BY t.Id;
SELECT Id,Code,Name,Type,SystemKey,IsPostingAccount,IsActive FROM accounting.Accounts WHERE CompanyId=2 ORDER BY Code;
""";
await using var reader = await command.ExecuteReaderAsync();
var result = 0;
do {
 Console.WriteLine("Result " + ++result);
 while(await reader.ReadAsync()) {
  for(var i=0;i<reader.FieldCount;i++) Console.Write(reader.GetName(i)+"="+(reader.IsDBNull(i)?"NULL":reader.GetValue(i))+"; ");
  Console.WriteLine();
 }
} while(await reader.NextResultAsync());

