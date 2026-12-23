using Microsoft.AspNetCore.Builder;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Services;

internal static class InvoiceContactPdfChecks
{
    public static void Run(bool isEstimate = false, bool isCreditNote = false, bool isReceipt = false)
    {
        var root = Directory.GetCurrentDirectory();
        var environment = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = Path.Combine(root, "SalesInvoiceService.API"),
            EnvironmentName = "Testing"
        }).Environment;
        var invoice = new SalesInvoiceResponseDto
        {
            InvoiceNumber = isEstimate ? "QTN-02-2026-000001" : "INV-02-2026-000001",
            CompanyName = "Example PVT",
            ClientName = "Client record name",
            ContactPerson = "Primary Contact",
            ClientContactPerson = "Current client contact",
            ClientPhone = "+91 9999900000",
            ClientEmail = "accounts@example.test",
            BillingAddress = "Customer office, Business Park\nNavi Mumbai, Maharashtra, India, 400701\nAdditional billing address line",
            Currency = "INR",
            InvoiceDate = new DateOnly(2026, 12, 15),
            DueDate = new DateOnly(2026, 12, 31),
            Status = SalesInvoiceStatus.Issued,
            SubTotal = 100,
            GrandTotal = 100,
            Issuer = new BranchInvoiceProfileFieldsDto
            {
                CompanyName = "Turbhe branch",
                Address = "Business office, Turbhe",
                CountryCode = "IN"
            },
            Items =
            [
                new SalesInvoiceItemResponseDto
                {
                    LineNumber = 1,
                    ServiceName = "Service below customer details",
                    Unit = ServiceUnit.FixedFee,
                    Quantity = 1,
                    UnitPrice = 100,
                    LineTotal = 100
                }
            ]
        };

        var output = Path.Combine(root, "tmp", "pdfs");
        Directory.CreateDirectory(output);
        var renderer = new InvoicePdfRenderer(environment);
        var filePrefix = isReceipt ? "receipt" : isCreditNote ? "credit-note" : isEstimate ? "estimate" : "invoice";

        byte[] RenderDocument()
        {
            if (isReceipt)
            {
                return renderer.RenderReceipt(invoice, new SalesInvoicePaymentResponseDto
                {
                    PaymentNumber = "PAY-02-2026-000001",
                    InvoiceNumber = invoice.InvoiceNumber!,
                    ClientName = invoice.ClientName,
                    PaymentDate = invoice.InvoiceDate,
                    Currency = invoice.Currency,
                    Branch = "Turbhe",
                    Amount = 100,
                    PaymentMode = "Bank transfer",
                    BankAccountName = "Customer bank"
                });
            }

            if (!isCreditNote)
            {
                return renderer.Render(invoice, isEstimate: isEstimate);
            }

            return renderer.RenderCreditNote(new SalesCreditNoteResponseDto
            {
                CreditNoteNumber = "CDN-02-2026-000001",
                InvoiceNumber = invoice.InvoiceNumber!,
                ClientName = invoice.ClientName,
                CompanyName = invoice.CompanyName,
                ContactPerson = "Saved contact",
                ClientContactPerson = invoice.ContactPerson,
                ClientPhone = invoice.ClientPhone,
                ClientEmail = invoice.ClientEmail,
                BillingAddress = invoice.BillingAddress,
                CreditNoteDate = invoice.InvoiceDate,
                Currency = invoice.Currency,
                Reason = "Adjustment",
                SubTotal = invoice.SubTotal,
                GrandTotal = invoice.GrandTotal,
                Status = SalesCreditNoteStatus.Issued,
                Items = invoice.Items.Select(item => new SalesCreditNoteItemResponseDto
                {
                    LineNumber = item.LineNumber,
                    ServiceName = item.ServiceName,
                    Unit = item.Unit,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    LineTotal = item.LineTotal
                }).ToList()
            }, invoice.Issuer!);
        }

        File.WriteAllBytes(
            Path.Combine(output, $"{filePrefix}-client-contact-check.pdf"),
            RenderDocument());

        invoice.ClientPhone = string.Empty;
        invoice.ClientEmail = string.Empty;
        File.WriteAllBytes(
            Path.Combine(output, $"{filePrefix}-without-contact-details-check.pdf"),
            RenderDocument());

        if (isReceipt)
        {
            invoice.BillingAddress = string.Join("\n", Enumerable.Repeat("Additional customer billing address line", 10));
            invoice.ClientPhone = "+91 9999900000";
            invoice.ClientEmail = "accounts@example.test";
            File.WriteAllBytes(
                Path.Combine(output, "receipt-long-address-contact-check.pdf"),
                RenderDocument());
        }

        Console.WriteLine($"PASS: {filePrefix} PDFs render with client phone/email and with missing optional contact details.");
    }
}
