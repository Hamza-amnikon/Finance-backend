using SparkFinance.Database;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Repositories;

if (args.Contains("--quotation-checks"))
{
    QuotationNumberChecks.Run();
    return;
}

var databaseName = "InvoiceNumberingChecks_" + Guid.NewGuid().ToString("N");
var connection = $"Server=(localdb)\\MSSQLLocalDB;Database={databaseName};Trusted_Connection=True;TrustServerCertificate=True";
var options = new DbContextOptionsBuilder<SalesInvoiceDbContext>()
    .UseSqlServer(connection)
    .Options;

await using var setup = new SalesInvoiceDbContext(options);
var created = false;

void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }

    Console.WriteLine("PASS: " + message);
}

async Task<SalesInvoice> Issue(string branchName, DateOnly date)
{
    await using var context = new SalesInvoiceDbContext(options);
    var repository = new SalesInvoiceRepository(context);
    var invoice = new SalesInvoice
    {
        ClientId = Guid.NewGuid(),
        ClientName = "Numbering test",
        Branch = branchName,
        Currency = "USD",
        InvoiceDate = date,
        DueDate = date.AddDays(7),
        Status = SalesInvoiceStatus.Draft
    };

    await repository.CreateAsync(invoice, CancellationToken.None);
    var version = invoice.RowVersion.ToArray();
    context.ChangeTracker.Clear();
    invoice.Status = SalesInvoiceStatus.Issued;

    return await repository.IssueAsync(invoice, version, CancellationToken.None);
}

try
{
    created = await setup.Database.EnsureCreatedAsync();

    if (!created)
    {
        throw new InvalidOperationException("Refusing to reuse an existing test database.");
    }

    setup.BranchMasters.AddRange(
        new BranchMaster { Name = "Office Alpha", InvoiceNumberPrefix = "01" },
        new BranchMaster { Name = "Office Beta", InvoiceNumberPrefix = "02" },
        new BranchMaster { Name = "Office Other", InvoiceNumberPrefix = "HQ9" },
        new BranchMaster { Name = "Office Legacy" });
    await setup.SaveChangesAsync();

    var date = new DateOnly(2026, 11, 12);
    var first = await Issue("Office Alpha", date);
    var second = await Issue("Office Beta", date);
    var third = await Issue("Office Alpha", date);
    var other = await Issue("Office Other", date);
    try
    {
        await Issue("Office Legacy", date);
        throw new InvalidOperationException("A missing branch code was accepted.");
    }
    catch (ArgumentException)
    {
        Check(true, "New documents require a configured branch code.");
    }

    Check(first.InvoiceNumber == "INV-01-2026-000001", "Prefix comes from the saved branch, independent of branch name.");
    Check(second.InvoiceNumber == "INV-02-2026-000001", "Each branch starts an independent annual sequence.");
    Check(third.InvoiceNumber == "INV-01-2026-000002", "Repeated issuance of new drafts advances the sequence without duplicate numbers.");
    Check(other.InvoiceNumber == "INV-HQ9-2026-000001", "Future branch prefixes do not require a source-code mapping.");

    var branch = await setup.BranchMasters.SingleAsync(entry => entry.Name == "Office Alpha");
    branch.InvoiceNumberPrefix = "A7";
    await setup.SaveChangesAsync();

    var changed = await Issue("Office Alpha", date);
    var nextMonth = await Issue("Office Beta", date.AddMonths(1));

    Check(changed.InvoiceNumber == "INV-A7-2026-000001", "A changed saved prefix applies to future invoices.");
    Check(nextMonth.InvoiceNumber == "INV-02-2026-000002", "The sequence continues across months in the same year.");
    Check(await setup.SalesInvoices.AsNoTracking().Where(entry => entry.Id == first.Id)
        .Select(entry => entry.InvoiceNumber).SingleAsync() == first.InvoiceNumber,
        "Previously issued numbers remain unchanged after branch settings change.");

    await using var conflictContext = new SalesInvoiceDbContext(options);
    var stale = await conflictContext.SalesInvoices.AsNoTracking().SingleAsync(entry => entry.Id == third.Id);
    var staleRepository = new SalesInvoiceRepository(conflictContext);

    try
    {
        await staleRepository.IssueAsync(stale, new byte[8], CancellationToken.None);
        throw new InvalidOperationException("Stale version was accepted.");
    }
    catch (DbUpdateConcurrencyException)
    {
        Check(true, "A stale version cannot overwrite a saved invoice number.");
    }

    await using var verification = new SalesInvoiceDbContext(options);
    var counter = await verification.Set<DocumentNumberCounter>().SingleAsync(entry => entry.ScopeKey == "INV-01-2026");
    Check(counter.LastNumber == 2, "Failed issuance does not advance the counter.");
    var nextYear = await Issue("Office Beta", date.AddYears(1));
    Check(nextYear.InvoiceNumber == "INV-02-2027-000001", "A new year starts a new sequence.");
    var concurrent = await Task.WhenAll(Enumerable.Range(0, 8)
        .Select(_ => Issue("Office Beta", date)));
    Check(concurrent.Select(entry => entry.InvoiceNumber).Distinct().Count() == 8,
        "Concurrent issuance assigns unique numbers within the branch and year.");
    await DocumentNumberingChecks.RunAsync(connection, Check);
}
finally
{
    if (created)
    {
        await setup.Database.EnsureDeletedAsync();
    }
}
