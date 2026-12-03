using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;

namespace SalesInvoiceService.API.Services
{
    public interface ISalesCreditNoteService
    {
        Task<SalesCreditNoteResponseDto> PreviewAsync(
            CreateSalesCreditNoteDto dto,
            CancellationToken cancellationToken);

        Task<SalesCreditNoteResponseDto> CreateAsync(
            CreateSalesCreditNoteDto dto,
            CancellationToken cancellationToken);

        Task<SalesCreditNoteResponseDto?> UpdateAsync(
            int id,
            UpdateSalesCreditNoteDto dto,
            CancellationToken cancellationToken);

        Task<SalesCreditNoteResponseDto?> GetByIdAsync(
            int id,
            CancellationToken cancellationToken);

        Task<(
            List<SalesCreditNoteResponseDto> Items,
            int Total)> GetPagedAsync(
                int page,
                int pageSize,
                string? search,
                SalesCreditNoteStatus? status,
                CancellationToken cancellationToken,
                string? branch = null,
                string[]? allowedBranches = null);

        Task<SalesCreditNoteResponseDto?> IssueAsync(
            int id,
            IssueSalesCreditNoteDto dto,
            CancellationToken cancellationToken);
    }
}
