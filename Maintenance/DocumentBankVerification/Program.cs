extern alias OrderApi;
extern alias BillApi;

using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Repositories;
using SalesInvoiceService.API.Services;
using BillDto = BillApi::BillService.API.DTOs;
using BillModels = BillApi::BillService.API.Models;
using BillRenderer = BillApi::BillService.API.Services.BillPdfRenderer;
using OrderDto = OrderApi::PurchaseOrderService.API.DTOs;
using OrderModels = OrderApi::PurchaseOrderService.API.Models;
using OrderRenderer = OrderApi::PurchaseOrderService.API.Services.PurchaseOrderPdfRenderer;

// Read-only current profiles plus in-memory verification samples. No application
// workers, email services, migrations or document saving are invoked.
var root = Directory.GetCurrentDirectory();
var output = Path.Combine(root, "tmp", "document-bank-verification");
Directory.CreateDirectory(output);
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "SalesInvoiceService.API"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
    .AddUserSecrets(typeof(SalesInvoiceDbContext).Assembly).AddEnvironmentVariables().Build();
var connection = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"))
{
    ApplicationIntent = ApplicationIntent.ReadOnly, ApplicationName = "FinanceReadOnlyDocumentBankVerification", ConnectTimeout = 10
};
if (connection.InitialCatalog != "SparkFinance")
{
    throw new InvalidOperationException("Unexpected database.");
}
await using var context = new SalesInvoiceDbContext(new DbContextOptionsBuilder<SalesInvoiceDbContext>().UseSqlServer(connection.ConnectionString).Options);
var service = new BranchService(new BranchRepository(context));
var branches = await service.GetActiveAsync(default);
var profiles = new List<BranchInvoiceProfileDto>();
var environment = WebApplication.CreateBuilder(new WebApplicationOptions
{
    EnvironmentName = "Testing", ContentRootPath = Path.Combine(root, "SalesInvoiceService.API")
}).Environment;
var generated = new List<string>();
var today = DateOnly.FromDateTime(DateTime.Today);
foreach (var branch in branches)
{
    var issuer = await service.GetInvoiceProfileAsync(branch.Id, default) ?? throw new InvalidOperationException("Branch profile missing.");
    if (new[] { issuer.BankAccountName, issuer.BankName, issuer.BankAccountNumber, issuer.BankIban, issuer.BankSwiftCode }.Any(value => !string.IsNullOrWhiteSpace(value)))
    {
        throw new InvalidOperationException("Current profile still contains bank details.");
    }
    profiles.Add(issuer);
    var currency = issuer.CountryCode == "AE" ? "AED" : "INR";
    var invoice = new SalesInvoiceResponseDto
    {
        InvoiceNumber = "CHECK-INV-" + branch.Id, ClientName = "Verification customer", CompanyName = "Verification customer",
        BillingAddress = "Verification only - not a saved transaction", Currency = currency, InvoiceDate = today, DueDate = today,
        Status = SalesInvoiceStatus.Issued, Issuer = issuer, Notes = "Verification sample only",
        Items = [new SalesInvoiceItemResponseDto { LineNumber = 1, ServiceName = "Preview verification only", Unit = ServiceUnit.FixedFee, Quantity = 1 }]
    };
    void Save(string kind, byte[] bytes)
    {
        var name = "branch-" + branch.Id + "-" + kind + ".pdf";
        File.WriteAllBytes(Path.Combine(output, name), bytes);
        generated.Add(name);
    }
    Save("invoice", new InvoicePdfRenderer(environment).Render(invoice));
    invoice.InvoiceNumber = "CHECK-QTN-" + branch.Id;
    Save("quotation", new InvoicePdfRenderer(environment).Render(invoice, isEstimate: true));
    invoice.InvoiceNumber = "CHECK-INV-" + branch.Id;
    Save("credit-note", new InvoicePdfRenderer(environment).RenderCreditNote(new SalesCreditNoteResponseDto
    {
        CreditNoteNumber = "CHECK-CDN-" + branch.Id, InvoiceNumber = invoice.InvoiceNumber, ClientName = invoice.ClientName,
        CompanyName = invoice.CompanyName, BillingAddress = invoice.BillingAddress, CreditNoteDate = today,
        Currency = currency, Reason = "Verification sample only", Status = SalesCreditNoteStatus.Issued,
        Items = [new SalesCreditNoteItemResponseDto { LineNumber = 1, ServiceName = "Preview verification only", Unit = ServiceUnit.FixedFee, Quantity = 1 }]
    }, issuer));
    Save("payment-receipt", new InvoicePdfRenderer(environment).RenderReceipt(invoice, new SalesInvoicePaymentResponseDto
    {
        PaymentNumber = "CHECK-PAY-" + branch.Id, InvoiceNumber = invoice.InvoiceNumber, ClientName = invoice.ClientName,
        Branch = branch.Name, Currency = currency, PaymentDate = today, PaymentMode = "Cash", Notes = "Verification sample only",
        BankAccountName = "", BankAccountId = null
    }));
    Save("purchase-order", new OrderRenderer().Render(new OrderDto.PurchaseOrderResponseDto
    {
        PurchaseOrderNumber = "CHECK-PUR-" + branch.Id, VendorName = "Verification vendor", CompanyName = "Verification vendor",
        BillingAddress = invoice.BillingAddress, OrderDate = today, Currency = currency, CurrencyDecimalPlaces = 2,
        Branch = branch.Name, Status = OrderModels.PurchaseOrderStatus.Issued, Notes = "Verification sample only",
        Items = [new OrderDto.PurchaseOrderItemResponseDto { LineNumber = 1, ItemName = "Preview verification only", Quantity = 1 }]
    }, new OrderModels.PurchaseBranchLookup
    {
        Id = branch.Id, Name = branch.Name, CompanyName = issuer.CompanyName, Address = issuer.Address,
        CountryCode = issuer.CountryCode, CompanyRegistrationNumber = issuer.CompanyRegistrationNumber,
        TaxRegistrationNumber = issuer.TaxRegistrationNumber, Phone = issuer.Phone, Email = issuer.Email
    }));
    Save("bill", new BillRenderer().Render(new BillDto.BillResponseDto
    {
        BillNumber = "CHECK-BILL-" + branch.Id, VendorName = "Verification vendor", CompanyName = "Verification vendor",
        BillingAddress = invoice.BillingAddress, BillDate = today, Currency = currency, CurrencyDecimalPlaces = 2,
        Branch = branch.Name, Status = BillModels.BillStatus.Issued, Notes = "Verification sample only",
        Items = [new BillDto.BillItemResponseDto { LineNumber = 1, ItemName = "Preview verification only", Quantity = 1 }]
    }, new BillModels.PurchaseBranchLookup
    {
        Id = branch.Id, Name = branch.Name, CompanyName = issuer.CompanyName, Address = issuer.Address,
        CountryCode = issuer.CountryCode, CompanyRegistrationNumber = issuer.CompanyRegistrationNumber,
        TaxRegistrationNumber = issuer.TaxRegistrationNumber, Phone = issuer.Phone, Email = issuer.Email
    }));
}
await File.WriteAllTextAsync(Path.Combine(output, "current-profiles.json"), JsonSerializer.Serialize(profiles, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
await File.WriteAllTextAsync(Path.Combine(output, "pdf-manifest.json"), JsonSerializer.Serialize(new { branches = profiles.Count, generated, liveRecordsCreated = 0, emailsSent = 0 }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Verified {profiles.Count} current branch profiles have empty bank details; generated {generated.Count} in-memory-sample PDFs without saving business records or emailing.");
