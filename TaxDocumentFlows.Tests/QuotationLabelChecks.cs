using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using PdfSharp.Pdf.IO;
using SalesEstimateService.API.DTOs;
using SalesEstimateService.API.Services;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Services;

internal static class QuotationLabelChecks
{
    public static async Task RunAsync()
    {
        using var client = new HttpClient(new ConversionHandler())
        {
            BaseAddress = new Uri("https://finance.example.test/")
        };
        var result = await new InvoiceApiService(client).CreateFromEstimateAsync(
            5,
            new ConvertSalesEstimateDto
            {
                RowVersion = new byte[8],
                InvoiceDate = new DateOnly(2026, 12, 17),
                DueDate = new DateOnly(2026, 12, 31)
            },
            default);
        Check(result.Id == 7 && result.SourceEstimateId == 5,
            "Quotation conversion preserves the existing API contract and linked record ID");

        var environment = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = Path.Combine(Directory.GetCurrentDirectory(), "SalesInvoiceService.API"),
            EnvironmentName = "Testing"
        }).Environment;
        var bytes = new InvoicePdfRenderer(environment).Render(new SalesInvoiceResponseDto
        {
            InvoiceNumber = "QTN-02-2026-000004",
            InvoiceDate = new DateOnly(2026, 12, 17),
            DueDate = new DateOnly(2026, 12, 31),
            Currency = "INR",
            ClientName = "Client",
            Issuer = new BranchInvoiceProfileFieldsDto { CompanyName = "Company", CountryCode = "IN" },
            Items = []
        }, isEstimate: true);
        using var stream = new MemoryStream(bytes);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Check(document.Info.Title == "Quotation QTN-02-2026-000004",
            "Generated PDF metadata uses Quotation and the QTN number");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        Console.WriteLine("PASS: " + message);
    }

    private sealed class ConversionHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsolutePath == "/api/sales-invoices/from-estimate",
                "Renaming visible labels does not change the internal conversion route");
            var body = await request.Content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken);
            Check(body.GetProperty("estimateId").GetInt32() == 5,
                "Conversion retains the original source ID payload");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ConvertedInvoiceDto { Id = 7, SourceEstimateId = 5 })
            };
        }
    }
}
