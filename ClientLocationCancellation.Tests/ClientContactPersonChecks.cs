using System.ComponentModel.DataAnnotations;
using ClientService.API.DTOs;
using ClientService.API.Models;
using ClientService.API.Repositories;
using ClientService.API.Services;

internal static class ClientContactPersonChecks
{
    public static async Task RunAsync()
    {
        var repository = new ClientRepositoryStub();
        var service = new ClientService.API.Services.ClientService(
            repository,
            new BranchLookupStub());

        var created = await service.CreateAsync(new CreateClientDto
        {
            Name = "Customer account",
            CompanyName = "Customer company",
            ContactPerson = "  Primary contact  ",
            Branch = "Test branch",
            Currency = "INR"
        }, default);

        Check(created.ContactPerson == "Primary contact" &&
            repository.Client?.ContactPerson == "Primary contact",
            "Creating a client trims and returns its separate contact person");
        Check(created.Name == "Customer account" && created.CompanyName == "Customer company",
            "Contact person does not replace the client or company name");

        var updated = await service.UpdateAsync(created.Id, new UpdateClientDto
        {
            Name = created.Name,
            CompanyName = created.CompanyName,
            ContactPerson = "Replacement contact",
            Branch = created.Branch,
            Currency = created.Currency,
            RowVersion = created.RowVersion
        }, default);

        Check(updated?.ContactPerson == "Replacement contact" &&
            (await service.GetByIdAsync(created.Id, default))?.ContactPerson == "Replacement contact",
            "Updating and reloading a client retains the contact person");

        var cleared = await service.UpdateAsync(created.Id, new UpdateClientDto
        {
            Name = created.Name,
            CompanyName = created.CompanyName,
            ContactPerson = "   ",
            Branch = created.Branch,
            Currency = created.Currency,
            RowVersion = created.RowVersion
        }, default);

        Check(cleared?.ContactPerson == string.Empty,
            "Contact person is optional and can be cleared");

        var dto = new CreateClientDto();
        var validation = new ValidationContext(dto)
        {
            MemberName = nameof(dto.ContactPerson)
        };

        Check(!Validator.TryValidateProperty(new string('A', 201), validation, []),
            "Contact person names longer than 200 characters are rejected");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }

    private sealed class BranchLookupStub : IBranchLookupService
    {
        public Task<string?> GetActiveNameAsync(string name, CancellationToken cancellationToken)
        {
            return Task.FromResult<string?>(name);
        }
    }

    private sealed class ClientRepositoryStub : IClientRepository
    {
        public Client? Client { get; private set; }

        public Task<Client> CreateAsync(Client client, CancellationToken cancellationToken)
        {
            Client = client;
            return Task.FromResult(client);
        }

        public Task<Client?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            return Task.FromResult(Client?.Id == id ? Client : null);
        }

        public Task<Client> UpdateAsync(Client client, byte[] rowVersion, CancellationToken cancellationToken)
        {
            Client = client;
            return Task.FromResult(client);
        }

        public Task<(List<Client> Data, int Total)> GetAllAsync(
            int page,
            int pageSize,
            string? search,
            CancellationToken cancellationToken,
            bool? isActive = null,
            string[]? allowedBranches = null)
        {
            throw new NotSupportedException();
        }
    }
}
