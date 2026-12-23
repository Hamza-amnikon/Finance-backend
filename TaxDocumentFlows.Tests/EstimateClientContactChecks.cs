using SalesEstimateService.API.DTOs;
using SalesEstimateService.API.Models;
using SalesEstimateService.API.Repositories;
using SalesEstimateService.API.Services;
using EstimateService = SalesEstimateService.API.Services.SalesEstimateService;

internal static class EstimateClientContactChecks
{
    public static async Task RunAsync()
    {
        var estimate = new SalesEstimate
        {
            Id = 9,
            ClientId = Guid.NewGuid(),
            ContactPerson = "Saved contact",
            Branch = "Turbhe",
            EmailSentAtUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc)
        };
        var clients = new ClientLookup
        {
            Client = new EstimateClientDto
            {
                Id = estimate.ClientId,
                Branch = " Turbhe ",
                ContactPerson = "  Current client contact  ",
                Phone = "  +91 9999900000  ",
                Email = "  accounts@example.test  "
            }
        };
        var repository = new EstimateRepository(estimate);
        var service = new EstimateService(repository, clients, null!, null!, null!);
        var response = await service.GetByIdAsync(estimate.Id, default);
        Check(response?.EmailSentAtUtc == estimate.EmailSentAtUtc,
            "Quotation details retain confirmed email status when reopened");
        Check(response?.ClientContactPerson == "Current client contact" &&
            response.ClientPhone == "+91 9999900000" && response.ClientEmail == "accounts@example.test",
            "Estimate displays pull and trim contact person, phone and email from Clients");
        Check(response?.ContactPerson == "Saved contact" && estimate.ContactPerson == "Saved contact",
            "Current display contacts do not overwrite the estimate's saved conversion details");

        clients.Client.ContactPerson = string.Empty;
        clients.Client.Phone = string.Empty;
        clients.Client.Email = null;
        response = await service.GetByIdAsync(estimate.Id, default);
        Check(response?.ClientContactPerson == string.Empty && response.ClientPhone == string.Empty && response.ClientEmail == string.Empty,
            "Cleared client contact values remain blank in the estimate display");

        clients.Client.ContactPerson = "Another branch contact";
        clients.Client.Phone = "Another branch phone";
        clients.Client.Email = "other@example.test";
        clients.Client.Branch = "Dubai";
        response = await service.GetByIdAsync(estimate.Id, default);
        Check(response?.ClientContactPerson == null && response.ClientPhone == string.Empty && response.ClientEmail == string.Empty,
            "Contact details cannot cross estimate branches");

        clients.Client.Branch = estimate.Branch;
        clients.Client.Id = Guid.NewGuid();
        response = await service.GetByIdAsync(estimate.Id, default);
        Check(response?.ClientContactPerson == null && response.ClientPhone == string.Empty,
            "A different client identity cannot populate the estimate");

        clients.Client.Id = estimate.ClientId;
        estimate.ContactPerson = string.Empty;
        response = await service.GetByIdAsync(estimate.Id, default);
        Check(response?.ContactPerson == clients.Client.ContactPerson,
            "Legacy estimates retain their current-client contact fallback");
        clients.Client = null;
        Check((await service.GetByIdAsync(estimate.Id, default))?.Id == estimate.Id,
            "A deleted client does not hide the saved estimate");
        clients.Unavailable = true;
        Check((await service.GetByIdAsync(estimate.Id, default))?.Id == estimate.Id,
            "Client Service failure does not hide the saved estimate");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await service.GetByIdAsync(estimate.Id, cancellation.Token);
            throw new InvalidOperationException("Caller cancellation was swallowed.");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("PASS: Estimate contact lookup propagates cancellation.");
        }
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
        public EstimateClientDto? Client { get; set; }
        public bool Unavailable { get; set; }

        public Task<EstimateClientDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Unavailable)
            {
                throw new HttpRequestException("Client Service unavailable.");
            }

            return Task.FromResult(Client);
        }
    }

    private sealed class EstimateRepository(SalesEstimate estimate) : ISalesEstimateRepository
    {
        public Task<SalesEstimate?> GetByIdAsync(int id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<SalesEstimate?>(estimate);
        }

        public Task<SalesEstimate> CreateAsync(SalesEstimate value, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<(List<SalesEstimate> Data, int Total)> GetAllAsync(
            int page, int pageSize, string? search, SalesEstimateStatus? status,
            CancellationToken cancellationToken, string? branch = null, string[]? allowedBranches = null)
        {
            throw new NotSupportedException();
        }

        public Task<SalesEstimate?> CompleteConversionAsync(int id, int invoiceId, byte[] rowVersion, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<SalesEstimate?> ChangeStatusAsync(int id, SalesEstimateStatus target, byte[] rowVersion, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<SalesEstimate?> UpdateDraftAsync(SalesEstimate value, byte[] rowVersion, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }
}
