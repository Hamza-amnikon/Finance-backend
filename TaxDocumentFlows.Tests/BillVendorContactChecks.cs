using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using BillService.API.Data;
using BillService.API.DTOs;
using BillService.API.Models;
using BillService.API.Repositories;
using BillService.API.Services;
using BillApplicationService = BillService.API.Services.BillService;

internal static class BillVendorContactChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new BillDbContext(
            new DbContextOptionsBuilder<BillDbContext>().UseSqlite(connection).Options);
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE VendorMaster(
                Id TEXT NOT NULL, Branch TEXT NOT NULL,
                ContactPerson TEXT, Phone TEXT, Email TEXT);
            """);
        var order = new Bill
        {
            Id = 7,
            VendorId = Guid.NewGuid(),
            Branch = "Turbhe",
            VendorName = "Saved vendor name",
            CompanyName = "Saved company",
            BillingAddress = "Saved billing address",
            Currency = "INR",
            GrandTotal = 100
        };
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO VendorMaster(Id,Branch,ContactPerson,Phone,Email)
            VALUES({order.VendorId},{order.Branch},{"  Vendor Contact  "},{"  +91 9999900000  "},{"  orders@example.test  "});
            """);

        var repository = DispatchProxy.Create<IBillRepository, BillRepositoryProxy>();
        var proxy = (BillRepositoryProxy)(object)repository;
        proxy.Order = order;
        var service = new BillApplicationService(context, repository, null!, null!, null!, null!);
        var response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "Vendor Contact" &&
            response.VendorPhone == "+91 9999900000" && response.VendorEmail == "orders@example.test",
            "Bills pull and trim vendor contact person, phone and email from VendorMaster");
        Check(response?.CompanyName == "Saved company" && response.BillingAddress == "Saved billing address" && response.GrandTotal == 100,
            "Vendor contact lookup preserves saved bill details and amounts");

        await context.Database.ExecuteSqlRawAsync("UPDATE VendorMaster SET ContactPerson='Updated contact',Phone='Updated phone',Email='updated@example.test'");
        response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "Updated contact" && response.VendorPhone == "Updated phone" && response.VendorEmail == "updated@example.test",
            "Changes in Vendors are reflected when an existing bill is reopened");

        await context.Database.ExecuteSqlRawAsync("UPDATE VendorMaster SET ContactPerson='',Phone='',Email=NULL");
        response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "" && response.VendorPhone == "" && response.VendorEmail == "",
            "Blank vendor contact fields remain blank");

        await context.Database.ExecuteSqlRawAsync("UPDATE VendorMaster SET Branch='Dubai',ContactPerson='Other branch contact',Phone='Other phone'");
        response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "" && response.VendorPhone == "",
            "A vendor in a different branch cannot supply contact details");

        await context.Database.ExecuteSqlRawAsync("DELETE FROM VendorMaster");
        Check((await service.GetByIdAsync(order.Id, default))?.Id == order.Id,
            "A missing vendor does not hide the saved bill");
        proxy.Order = null;
        Check(await service.GetByIdAsync(order.Id, default) == null, "A missing bill remains missing");

        RenderPdfSamples();
    }

    private static void RenderPdfSamples()
    {
        var order = new BillResponseDto
        {
            BillNumber = "BILL-02-2026-000001",
            VendorName = "Vendor record name",
            CompanyName = "Example Supplies PVT",
            VendorContactPerson = "Vendor Contact",
            VendorPhone = "+91 9999900000",
            VendorEmail = "orders@example.test",
            BillingAddress = "Vendor office, Business Park\nNavi Mumbai, Maharashtra, India, 400701",
            BillDate = new DateOnly(2026, 12, 15),
            Currency = "INR",
            CurrencyDecimalPlaces = 2,
            Status = BillStatus.Issued,
            SubTotal = 100,
            GrandTotal = 100,
            Items =
            [
                new BillItemResponseDto
                {
                    LineNumber = 1,
                    ItemName = "Service below vendor contact details",
                    Quantity = 1,
                    UnitPrice = 100,
                    LineTotal = 100
                }
            ]
        };
        var branch = new PurchaseBranchLookup
        {
            Name = "Turbhe",
            CompanyName = "Turbhe branch",
            Address = "Business office, Turbhe"
        };
        var renderer = new BillPdfRenderer();
        var output = Path.Combine(Directory.GetCurrentDirectory(), "tmp", "pdfs");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "bill-vendor-contact-check.pdf"), renderer.Render(order, branch));
        order.BillingAddress = string.Join("\n", Enumerable.Repeat("Additional vendor billing address line", 10));
        File.WriteAllBytes(Path.Combine(output, "bill-long-address-contact-check.pdf"), renderer.Render(order, branch));
        order.VendorContactPerson = "";
        order.VendorPhone = "";
        order.VendorEmail = "";
        File.WriteAllBytes(Path.Combine(output, "bill-without-contact-check.pdf"), renderer.Render(order, branch));
        Console.WriteLine("PASS: Bill PDFs render with vendor contacts, blank contacts and long addresses.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }

    public class BillRepositoryProxy : DispatchProxy
    {
        public Bill? Order { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IBillRepository.GetByIdAsync))
            {
                ((CancellationToken)args![1]!).ThrowIfCancellationRequested();
                return Task.FromResult(Order);
            }

            throw new NotSupportedException();
        }
    }
}
