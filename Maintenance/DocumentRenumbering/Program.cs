using Finance.Maintenance;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using SalesInvoiceService.API.Data;

if (args.Length is < 2 or > 3 || args[0] is not ("prepare" or "verify" or "apply") ||
    (args.Length == 3 && args[2] != "--prefixes-only"))
{
    throw new ArgumentException("Usage: DocumentRenumbering <prepare|verify|apply> <backup-folder> [--prefixes-only]");
}

var configuration = new ConfigurationBuilder()
    .AddUserSecrets(typeof(SalesInvoiceDbContext).Assembly)
    .Build();
await using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Configure the invoice service development connection."));
await ExistingDocumentRenumbering.ExecuteAsync(connection, Path.GetFullPath(args[1]), args[0], args.Length == 3);
