using System.Text.Json;
using Finance.Maintenance;
using Microsoft.Data.SqlClient;

internal static class ExistingDocumentRenumberingChecks
{
    internal static async Task RunAsync(string connectionString, Action<bool, string> check)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        async Task Execute(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        async Task<string> Scalar(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(await command.ExecuteScalarAsync())!;
        }

        // Turn one existing document of each type into a historical-format fixture.
        await Execute("""
            UPDATE estimates.SalesEstimates SET EstimateNumber='EST/2026/012/001' WHERE Id=1;
            UPDATE purchases.PurchaseOrders SET PurchaseOrderNumber='PO/2026/012/001' WHERE Id=1;
            UPDATE purchases.Bills SET BillNumber='BILL/2026/012/001', SourcePurchaseOrderId=1,
                SourcePurchaseOrderNumber='PO/2026/012/001' WHERE Id=1;
            UPDATE purchases.VendorCredits SET VendorCreditNumber='VC/2026/012/001' WHERE Id=1;
            UPDATE purchases.PaymentsMade SET PaymentNumber='PM/2026/012/001',BillNumber='BILL/2026/012/001' WHERE Id=1;
            UPDATE sales.SalesCreditNotes SET CreditNoteNumber='CN/2026/012/001' WHERE Id=1;
            UPDATE sales.SalesInvoicePayments SET PaymentNumber='PAY-02-000001' WHERE Id=1;
            UPDATE sales.SalesInvoices SET SourceEstimateId=1,SourceEstimateNumber='EST/2026/012/001'
                WHERE InvoiceNumber='02-2026/012/987';
            EXEC('CREATE SCHEMA banking');
            """);
        await Execute("CREATE SCHEMA accounting;");
        await Execute("""
            CREATE TABLE banking.PaymentBankingLinks(Id int PRIMARY KEY,Source nvarchar(20),SourcePaymentId int,PaymentNumber nvarchar(50));
            INSERT INTO banking.PaymentBankingLinks VALUES(1,'Received',1,'PAY-000001'),(2,'Made',1,'PM/2026/012/001');
            CREATE TABLE banking.BankTransactions(Id int PRIMARY KEY,Reference nvarchar(200),Description nvarchar(1000),Notes nvarchar(2000),Amount decimal(18,4));
            INSERT INTO banking.BankTransactions VALUES(1,'BANK-REF','Payment received PAY-000001 for invoice 02-2026/012/987','',20);
            CREATE TABLE accounting.JournalEntries(Id int PRIMARY KEY,Source nvarchar(40),SourceDocumentId nvarchar(100),SourceDocumentNumber nvarchar(100),Reference nvarchar(100),Narration nvarchar(500),TotalDebit decimal(18,4),TotalCredit decimal(18,4));
            INSERT INTO accounting.JournalEntries VALUES(1,'PaymentReceived','1','PAY-000001','BANK-REF','Payment received PAY-000001',20,20);
            CREATE TABLE accounting.JournalEntryLines(Id int PRIMARY KEY,Description nvarchar(500),DebitAmount decimal(18,4),CreditAmount decimal(18,4));
            INSERT INTO accounting.JournalEntryLines VALUES(1,'Payment PAY-000001 for invoice 02-2026/012/987',20,0);
            """);
        var existingNumber = await Scalar("SELECT InvoiceNumber FROM sales.SalesInvoices WHERE Id=1");
        var folder = Path.Combine(Path.GetTempPath(), "FinanceRenumberingChecks-" + Guid.NewGuid().ToString("N"));
        await ExistingDocumentRenumbering.ExecuteAsync(connection, folder, "prepare");
        var plan = JsonSerializer.Deserialize<ExistingDocumentRenumbering.Plan>(
            await File.ReadAllTextAsync(Path.Combine(folder, "renumbering-plan.json")))!;
        check(plan.Mappings.Select(mapping => mapping.Kind).Distinct().Count() == 8,
            "The renumbering plan covers historical documents of all eight types.");
        await ExistingDocumentRenumbering.ExecuteAsync(connection, folder, "verify");
        check(await Scalar("SELECT EstimateNumber FROM estimates.SalesEstimates WHERE Id=1") == "EST/2026/012/001",
            "Verification rolls back every proposed number change.");
        await ExistingDocumentRenumbering.ExecuteAsync(connection, folder, "apply");
        check(await Scalar("SELECT InvoiceNumber FROM sales.SalesInvoices WHERE Id=1") == existingNumber,
            "Already modern document numbers are preserved.");
        var invoice = plan.Mappings.Single(mapping => mapping.Kind == "INV");
        var receipt = plan.Mappings.Single(mapping => mapping.Kind == "PAY").NewNumber;
        check(await Scalar("SELECT SourceEstimateNumber FROM sales.SalesInvoices WHERE InvoiceNumber='" + invoice.NewNumber + "'")
            == plan.Mappings.Single(mapping => mapping.Kind == "EST").NewNumber,
            "Converted invoices retain the newly numbered estimate reference.");
        check(await Scalar("SELECT SourcePurchaseOrderNumber FROM purchases.Bills WHERE Id=1")
            == plan.Mappings.Single(mapping => mapping.Kind == "PO").NewNumber,
            "Converted bills retain the newly numbered purchase order reference.");
        check(await Scalar("SELECT BillNumber FROM purchases.PaymentsMade WHERE Id=1")
            == plan.Mappings.Single(mapping => mapping.Kind == "BILL").NewNumber,
            "Vendor payment snapshots use the renumbered bill.");
        check(await Scalar("SELECT PaymentNumber FROM banking.PaymentBankingLinks WHERE Id=1") == receipt &&
            (await Scalar("SELECT Description FROM banking.BankTransactions WHERE Id=1")).Contains(receipt),
            "Banking links and descriptions replace older receipt number aliases.");
        check(await Scalar("SELECT SourceDocumentNumber FROM accounting.JournalEntries WHERE Id=1") == receipt &&
            (await Scalar("SELECT Description FROM accounting.JournalEntryLines WHERE Id=1")).Contains(receipt),
            "Ledger source references and line descriptions use the renamed receipt.");
        check(await Scalar("SELECT Amount FROM banking.BankTransactions WHERE Id=1") == "20.0000" &&
            await Scalar("SELECT VendorInvoiceNumber FROM purchases.Bills WHERE Id=1") == "VENDOR-ORIGINAL-123",
            "Renumbering preserves financial amounts and vendor-supplied references.");
        await ExistingDocumentRenumbering.ExecuteAsync(connection, folder + "-rerun", "prepare");
        var rerun = JsonSerializer.Deserialize<ExistingDocumentRenumbering.Plan>(
            await File.ReadAllTextAsync(Path.Combine(folder + "-rerun", "renumbering-plan.json")))!;
        check(rerun.Mappings.Count == 0 && rerun.Patches.Count == 0,
            "Running the migration again does not renumber documents or alter references.");

        await Execute("""
            UPDATE sales.SalesCreditNotes SET CreditNoteNumber=REPLACE(CreditNoteNumber,'CDN-','CN-');
            UPDATE purchases.PurchaseOrders SET PurchaseOrderNumber=REPLACE(PurchaseOrderNumber,'PUR-','PO-');
            UPDATE purchases.VendorCredits SET VendorCreditNumber=REPLACE(VendorCreditNumber,'VCN-','VC-');
            UPDATE purchases.PaymentsMade SET PaymentNumber=REPLACE(PaymentNumber,'PMT-','PM-');
            UPDATE purchases.Bills SET SourcePurchaseOrderNumber=REPLACE(SourcePurchaseOrderNumber,'PUR-','PO-');
            UPDATE banking.PaymentBankingLinks SET PaymentNumber=REPLACE(PaymentNumber,'PMT-','PM-') WHERE Source='Made';
            INSERT INTO dbo.DocumentNumberCounters(ScopeKey,LastNumber) VALUES('CN-02-2026',123);
            """);
        var prefixFolder = folder + "-prefixes";
        await ExistingDocumentRenumbering.ExecuteAsync(connection, prefixFolder, "prepare", prefixesOnly: true);
        var prefixPlan = JsonSerializer.Deserialize<ExistingDocumentRenumbering.Plan>(
            await File.ReadAllTextAsync(Path.Combine(prefixFolder, "renumbering-plan.json")))!;
        check(prefixPlan.Mappings.Count == 4 && prefixPlan.Mappings.All(mapping =>
                mapping.OldNumber[mapping.OldNumber.IndexOf('-')..] == mapping.NewNumber[mapping.NewNumber.IndexOf('-')..]),
            "Prefix-only migration preserves every branch, year and six-digit sequence exactly.");
        check(prefixPlan.Mappings.Single(mapping => mapping.Kind == "CN").NewNumber.StartsWith("CDN-") &&
            prefixPlan.Mappings.Single(mapping => mapping.Kind == "PO").NewNumber.StartsWith("PUR-") &&
            prefixPlan.Mappings.Single(mapping => mapping.Kind == "VC").NewNumber.StartsWith("VCN-") &&
            prefixPlan.Mappings.Single(mapping => mapping.Kind == "PM").NewNumber.StartsWith("PMT-"),
            "Customer credit uses CDN, with PUR, VCN and PMT for the other three-letter prefixes.");
        await ExistingDocumentRenumbering.ExecuteAsync(connection, prefixFolder, "verify", prefixesOnly: true);
        await ExistingDocumentRenumbering.ExecuteAsync(connection, prefixFolder, "apply", prefixesOnly: true);
        check(await Scalar("SELECT LastNumber FROM dbo.DocumentNumberCounters WHERE ScopeKey='CDN-02-2026'") == "123",
            "The new prefix retains the largest saved sequence counter without resetting it.");
        check((await Scalar("SELECT SourcePurchaseOrderNumber FROM purchases.Bills WHERE Id=1")).StartsWith("PUR-") &&
            (await Scalar("SELECT PaymentNumber FROM banking.PaymentBankingLinks WHERE Source='Made'")).StartsWith("PMT-"),
            "Prefix-only migration updates linked purchase order and banking references.");
    }
}
