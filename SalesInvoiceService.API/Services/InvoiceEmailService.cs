using System.Globalization;
using System.Net.Mail;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using SalesInvoiceService.API.DTOs;

namespace SalesInvoiceService.API.Services
{
    public class InvoiceEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<InvoiceEmailService> _logger;

        public InvoiceEmailService(
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<InvoiceEmailService> logger)
        {
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        public async Task SendAsync(
            SalesInvoiceResponseDto invoice,
            string recipientEmail,
            string? actorId,
            CancellationToken cancellationToken,
            InvoicePdfPaymentSummary? paymentSummary = null,
            string? paymentNumber = null,
            bool isEstimate = false,
            SalesInvoicePaymentResponseDto? paymentReceipt = null)
        {
            var host = _configuration["InvoiceEmail:Host"];
            var userName = _configuration["InvoiceEmail:UserName"];
            var password = _configuration["InvoiceEmail:Password"];
            var fromAddress = _configuration["InvoiceEmail:FromAddress"];
            var port = _configuration.GetValue<int?>("InvoiceEmail:Port") ?? 587;

            if (string.IsNullOrWhiteSpace(host) ||
                string.IsNullOrWhiteSpace(userName) ||
                string.IsNullOrWhiteSpace(password) ||
                string.IsNullOrWhiteSpace(fromAddress))
            {
                throw new InvalidOperationException(
                    "Invoice email is not configured. Ask an administrator to set the verified sender and SMTP credentials.");
            }

            if (invoice.Issuer == null || string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            {
                throw new InvalidOperationException(
                    "This issued invoice is missing its saved company details.");
            }

            var recipient = new MailAddress(recipientEmail.Trim()).Address;
            var sender = new MailAddress(fromAddress.Trim()).Address;
            var renderer = new InvoicePdfRenderer(_environment);
            var pdf = paymentReceipt == null
                ? renderer.Render(invoice, paymentSummary, isEstimate)
                : renderer.RenderReceipt(invoice, paymentReceipt);
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(invoice.Issuer.CompanyName, sender));
            message.To.Add(MailboxAddress.Parse(recipient));
            message.Subject = paymentReceipt != null
                ? $"Payment receipt {paymentReceipt.PaymentNumber} for invoice {invoice.InvoiceNumber}"
                : isEstimate
                ? $"Estimate {invoice.InvoiceNumber} from {invoice.Issuer.CompanyName}"
                : paymentNumber == null
                    ? $"Invoice {invoice.InvoiceNumber} from {invoice.Issuer.CompanyName}"
                    : $"Payment {paymentNumber} for invoice {invoice.InvoiceNumber}";

            var body = new BodyBuilder
            {
                TextBody = paymentReceipt != null
                    ? $"Hello,\n\nPlease find payment receipt {paymentReceipt.PaymentNumber} " +
                      $"for invoice {invoice.InvoiceNumber} attached. " +
                      $"We received {paymentReceipt.Currency} {paymentReceipt.Amount:N2}.\n\n" +
                      $"Regards,\n{invoice.Issuer.CompanyName}"
                    : isEstimate
                    ? $"Hello,\n\nPlease find estimate {invoice.InvoiceNumber} attached. " +
                      $"The total is {invoice.Currency} {invoice.GrandTotal:N2}, " +
                      $"valid until {invoice.DueDate.ToString("dd/MMM/yyyy", CultureInfo.InvariantCulture)}.\n\n" +
                      $"Regards,\n{invoice.Issuer.CompanyName}"
                    : paymentNumber == null
                        ? $"Hello,\n\nPlease find invoice {invoice.InvoiceNumber} attached. " +
                          $"The total is {invoice.Currency} {invoice.GrandTotal:N2}, " +
                          $"due on {invoice.DueDate.ToString("dd/MMM/yyyy", CultureInfo.InvariantCulture)}.\n\n" +
                          $"Regards,\n{invoice.Issuer.CompanyName}"
                        : $"Hello,\n\nPlease find the invoice for payment {paymentNumber} " +
                          $"attached. This payment is {invoice.Currency} " +
                          $"{paymentSummary!.PaymentAmount:N2}.\n\n" +
                          $"Regards,\n{invoice.Issuer.CompanyName}"
            };
            var attachmentName = paymentReceipt != null
                ? $"Payment-Receipt-{paymentReceipt.PaymentNumber.Replace('/', '-')}.pdf"
                : isEstimate
                ? $"Estimate-{invoice.InvoiceNumber.Replace('/', '-')}.pdf"
                : paymentNumber == null
                    ? "Invoice.pdf"
                    : $"Invoice-Payment-{paymentNumber.Replace('/', '-')}.pdf";
            body.Attachments.Add(attachmentName, pdf, ContentType.Parse("application/pdf"));
            message.Body = body.ToMessageBody();

            using var client = new MailKit.Net.Smtp.SmtpClient();
            client.Timeout = 20000;
            await client.ConnectAsync(host, port, SecureSocketOptions.StartTls, cancellationToken);
            await client.AuthenticateAsync(userName, password, cancellationToken);
            await client.SendAsync(message, cancellationToken);
            try
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "SMTP disconnect failed after accepting invoice {InvoiceId}", invoice.Id);
            }

            _logger.LogInformation(
                "Invoice {InvoiceId} emailed to {Recipient} by {ActorId}",
                invoice.Id,
                recipient,
                actorId ?? "unavailable");
        }

        public async Task SendCreditNoteAsync(
            SalesCreditNoteResponseDto creditNote,
            string recipientEmail,
            string? actorId,
            CancellationToken cancellationToken)
        {
            var host = _configuration["InvoiceEmail:Host"];
            var userName = _configuration["InvoiceEmail:UserName"];
            var password = _configuration["InvoiceEmail:Password"];
            var fromAddress = _configuration["InvoiceEmail:FromAddress"];
            var port = _configuration.GetValue<int?>("InvoiceEmail:Port") ?? 587;

            if (string.IsNullOrWhiteSpace(host) ||
                string.IsNullOrWhiteSpace(userName) ||
                string.IsNullOrWhiteSpace(password) ||
                string.IsNullOrWhiteSpace(fromAddress))
            {
                throw new InvalidOperationException("Credit note email is not configured. Ask an administrator to check the sender and SMTP settings.");
            }

            if (creditNote.Issuer == null ||
                string.IsNullOrWhiteSpace(creditNote.CreditNoteNumber))
            {
                throw new InvalidOperationException("This issued credit note is missing its company details.");
            }

            var recipient = new MailAddress(recipientEmail.Trim()).Address;
            var sender = new MailAddress(fromAddress.Trim()).Address;
            var pdf = new InvoicePdfRenderer(_environment).RenderCreditNote(
                creditNote,
                creditNote.Issuer);
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(creditNote.Issuer.CompanyName, sender));
            message.To.Add(MailboxAddress.Parse(recipient));
            message.Subject = $"Credit note {creditNote.CreditNoteNumber} from {creditNote.Issuer.CompanyName}";

            var body = new BodyBuilder
            {
                TextBody = $"Hello,\n\nPlease find credit note {creditNote.CreditNoteNumber} " +
                    $"for invoice {creditNote.InvoiceNumber} attached. " +
                    $"The credit is {creditNote.Currency} {creditNote.GrandTotal:N2}.\n\n" +
                    $"Regards,\n{creditNote.Issuer.CompanyName}"
            };
            var safeNumber = creditNote.CreditNoteNumber
                .Replace('/', '-')
                .Replace('\\', '-');
            body.Attachments.Add(
                $"Credit-Note-{safeNumber}.pdf",
                pdf,
                ContentType.Parse("application/pdf"));
            message.Body = body.ToMessageBody();

            using var client = new MailKit.Net.Smtp.SmtpClient();
            client.Timeout = 20000;
            await client.ConnectAsync(host, port, SecureSocketOptions.StartTls, cancellationToken);
            await client.AuthenticateAsync(userName, password, cancellationToken);
            await client.SendAsync(message, cancellationToken);
            try
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "SMTP disconnect failed after accepting credit note {CreditNoteId}", creditNote.Id);
            }

            _logger.LogInformation(
                "Credit note {CreditNoteId} emailed to {Recipient} by {ActorId}",
                creditNote.Id,
                recipient,
                actorId ?? "unavailable");
        }

    }
}
