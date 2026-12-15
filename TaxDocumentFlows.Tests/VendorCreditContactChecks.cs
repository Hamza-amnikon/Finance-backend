using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VendorCreditService.API.Data;
using VendorCreditService.API.DTOs;
using VendorCreditService.API.Models;
using VendorCreditService.API.Repositories;
using VendorCreditService.API.Services;
using VendorCreditApplicationService = VendorCreditService.API.Services.VendorCreditService;

internal static class VendorCreditContactChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new VendorCreditDbContext(
            new DbContextOptionsBuilder<VendorCreditDbContext>().UseSqlite(connection).Options);
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE VendorMaster(
                Id TEXT NOT NULL, Branch TEXT NOT NULL,
                ContactPerson TEXT, Phone TEXT, Email TEXT);
            """);
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE VendorCreditApplications(
                Id INTEGER, RequestId TEXT, RequestFingerprint TEXT,
                VendorCreditId INTEGER, VendorCreditNumber TEXT, BillId INTEGER,
                BillNumber TEXT, Amount TEXT, Currency TEXT, ApplicationDate TEXT,
                Notes TEXT, Status TEXT, CreatedDate TEXT, VoidedDate TEXT,
                VoidReason TEXT, RowVersion BLOB);
            """);
        var order = new VendorCredit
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

        var repository = DispatchProxy.Create<IVendorCreditRepository, VendorCreditRepositoryProxy>();
        var proxy = (VendorCreditRepositoryProxy)(object)repository;
        proxy.Order = order;
        var service = new VendorCreditApplicationService(context, repository, null!);
        var response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "Vendor Contact" &&
            response.VendorPhone == "+91 9999900000" && response.VendorEmail == "orders@example.test",
            "Vendor credits pull and trim vendor contact person, phone and email from VendorMaster");
        Check(response?.CompanyName == "Saved company" && response.BillingAddress == "Saved billing address" && response.GrandTotal == 100,
            "Vendor contact lookup preserves saved vendor credit details and amounts");

        await context.Database.ExecuteSqlRawAsync("UPDATE VendorMaster SET ContactPerson='Updated contact',Phone='Updated phone',Email='updated@example.test'");
        response = await service.GetByIdAsync(order.Id, default);
        Check(response?.VendorContactPerson == "Updated contact" && response.VendorPhone == "Updated phone" && response.VendorEmail == "updated@example.test",
            "Changes in Vendors are reflected when an existing vendor credit is reopened");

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
            "A missing vendor does not hide the saved vendor credit");
        proxy.Order = null;
        Check(await service.GetByIdAsync(order.Id, default) == null, "A missing vendor credit remains missing");


    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }

    public class VendorCreditRepositoryProxy : DispatchProxy
    {
        public VendorCredit? Order { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IVendorCreditRepository.GetByIdAsync))
            {
                ((CancellationToken)args![1]!).ThrowIfCancellationRequested();
                return Task.FromResult(Order);
            }

            throw new NotSupportedException();
        }
    }
}
