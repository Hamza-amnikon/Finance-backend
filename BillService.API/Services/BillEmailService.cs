using System.Net.Mail;
using MailKit.Security;
using MimeKit;
using BillService.API.DTOs;
using BillService.API.Models;

namespace BillService.API.Services
{
    public sealed class BillEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly BillPdfRenderer _pdfRenderer;
        private readonly ILogger<BillEmailService> _logger;

        public BillEmailService(
            IConfiguration configuration,
            ILogger<BillEmailService> logger)
        {
            _configuration = configuration;
            _pdfRenderer = new BillPdfRenderer();
            _logger = logger;
        }

        public async Task SendAsync(
            BillResponseDto bill,
            PurchaseBranchLookup branch,
            string vendorEmail,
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
                throw new InvalidOperationException(
                    "Bill email is not configured. Check the SMTP settings for BillService.API.");
            }

            var recipient = new MailAddress(vendorEmail.Trim()).Address;
            var sender = new MailAddress(fromAddress.Trim()).Address;
            var companyName = string.IsNullOrWhiteSpace(branch.CompanyName)
                ? branch.Name
                : branch.CompanyName;
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(companyName, sender));
            message.To.Add(MailboxAddress.Parse(recipient));
            message.Subject = $"Bill {bill.BillNumber} from {companyName}";

            var body = new BodyBuilder
            {
                TextBody = $"Hello,\n\nPlease find bill {bill.BillNumber} attached. " +
                    $"The total is {bill.Currency} {bill.GrandTotal:N2}.\n\n" +
                    $"Regards,\n{companyName}"
            };
            var safeNumber = bill.BillNumber!
                .Replace('/', '-')
                .Replace('\\', '-');
            body.Attachments.Add(
                $"Bill-{safeNumber}.pdf",
                _pdfRenderer.Render(bill, branch),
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
                _logger.LogWarning(exception, "SMTP disconnect failed after sending bill {BillId}", bill.Id);
            }

            _logger.LogInformation(
                "Bill {BillId} emailed to {Recipient} by {ActorId}",
                bill.Id,
                recipient,
                actorId ?? "unavailable");
        }
    }
}
