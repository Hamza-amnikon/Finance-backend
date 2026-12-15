using SalesInvoiceService.API.DTOs;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using SalesInvoiceService.API.Controllers;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Repositories;
using SalesInvoiceService.API.Services;
using InvoiceService = SalesInvoiceService.API.Services.SalesInvoiceService;

internal static class InvoiceClientContactChecks
{
    public static async Task RunAsync()
    {
        var invoice = new SalesInvoice
        {
            Id = 7,
            ClientId = Guid.NewGuid(),
            CompanyName = "Saved company",
            ContactPerson = "Saved contact",
            BillingAddress = "Saved address",
            Branch = "Turbhe"
        };
        var clients = new ClientLookup
        {
            Client = new InvoiceClientDto
            {
                Id = invoice.ClientId,
                Branch = " Turbhe ",
                ContactPerson = "  Current client contact  ",
                Phone = "  +91 9999900000  ",
                Email = "  accounts@example.test  "
            }
        };
        var repository = new InvoiceRepository(invoice);
        var service = new InvoiceService(repository, clients, null!, null!, null!, null!, null!, null!, null!);
        var response = await service.GetByIdAsync(invoice.Id, default);
        Check(response?.ClientPhone == "+91 9999900000" && response.ClientEmail == "accounts@example.test",
            "Invoice phone/email are pulled and trimmed from the matching client");
        Check(response?.ClientContactPerson == "Current client contact",
            "The current Clients contact person is available for related document displays");
        Check(response?.CompanyName == "Saved company" && response.ContactPerson == "Saved contact" && response.BillingAddress == "Saved address",
            "Contact lookup preserves the invoice's saved customer details");

        var credits = DispatchProxy.Create<ISalesCreditNoteService, CreditNoteServiceProxy>();
        var creditProxy = (CreditNoteServiceProxy)(object)credits;
        creditProxy.Response = new SalesCreditNoteResponseDto
        {
            Id = 11,
            SalesInvoiceId = invoice.Id,
            ClientId = invoice.ClientId,
            Branch = invoice.Branch,
            ContactPerson = invoice.ContactPerson
        };
        var creditController = new SalesCreditNotesController(
            credits,
            NullLogger<SalesCreditNotesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        var creditResult = await creditController.GetById(11, service, default);
        var creditResponse = (creditResult as OkObjectResult)?.Value as SalesCreditNoteResponseDto;
        Check(creditResponse?.ClientContactPerson == "Current client contact" &&
            creditResponse.ClientPhone == "+91 9999900000" && creditResponse.ClientEmail == "accounts@example.test",
            "Credit-note detail responses carry the current client contact person, phone and email");
        Check(creditResponse?.ContactPerson == "Saved contact",
            "Credit-note contact displays preserve the original invoice contact snapshot");

        clients.Client.Phone = string.Empty;
        clients.Client.Email = null;
        response = await service.GetByIdAsync(invoice.Id, default);
        Check(response?.ClientPhone == string.Empty && response.ClientEmail == string.Empty,
            "Missing client phone/email remain blank");

        clients.Client.Phone = "Other branch phone";
        clients.Client.Email = "other@example.test";
        clients.Client.Branch = "Dubai";
        response = await service.GetByIdAsync(invoice.Id, default);
        Check(response?.ClientPhone == string.Empty && response.ClientEmail == string.Empty,
            "A moved client's contact details cannot cross invoice branches");

        clients.Client.Branch = invoice.Branch;
        clients.Client.Id = Guid.NewGuid();
        response = await service.GetByIdAsync(invoice.Id, default);
        Check(response?.ClientPhone == string.Empty && response.ClientEmail == string.Empty,
            "A mismatched client identity cannot populate the invoice");

        clients.Client = null;
        Check((await service.GetByIdAsync(invoice.Id, default))?.Id == invoice.Id,
            "A deleted client does not hide the saved invoice");
        clients.Unavailable = true;
        Check((await service.GetByIdAsync(invoice.Id, default))?.Id == invoice.Id,
            "A failed client lookup does not hide the saved invoice");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await service.GetByIdAsync(invoice.Id, cancellation.Token);
            throw new InvalidOperationException("Caller cancellation was swallowed.");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("PASS: Caller cancellation is propagated.");
        }

        repository.Invoice = null;
        Check(await service.GetByIdAsync(invoice.Id, default) == null,
            "A missing invoice remains missing");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }

    private sealed class ClientLookup : IClientApiService
    {
        public InvoiceClientDto? Client { get; set; }
        public bool Unavailable { get; set; }

        public Task<InvoiceClientDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Unavailable)
            {
                throw new HttpRequestException("Client Service unavailable.");
            }

            return Task.FromResult(Client);
        }
    }

    public class CreditNoteServiceProxy : DispatchProxy
    {
        public SalesCreditNoteResponseDto Response { get; set; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ISalesCreditNoteService.GetByIdAsync))
            {
                return Task.FromResult<SalesCreditNoteResponseDto?>(Response);
            }

            throw new NotSupportedException();
        }
    }

    private sealed class InvoiceRepository(SalesInvoice invoice) : ISalesInvoiceRepository
    {
        public SalesInvoice? Invoice { get; set; } = invoice;

        public Task<SalesInvoice?> GetByIdAsync(int id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Invoice);
        }

        public Task<SalesInvoice> CreateAsync(SalesInvoice value, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<SalesInvoice> IssueAsync(SalesInvoice value, byte[] rowVersion, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<(List<SalesInvoice> Data, int Total)> GetAllAsync(
            int page,
            int pageSize,
            CancellationToken cancellationToken,
            string? branch = null,
            string[]? allowedBranches = null)
        {
            throw new NotSupportedException();
        }
    }
}
