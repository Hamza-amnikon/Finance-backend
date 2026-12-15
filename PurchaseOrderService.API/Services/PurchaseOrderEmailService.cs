using System.Net.Mail;
using MailKit.Security;
using MimeKit;
using PurchaseOrderService.API.DTOs;
using PurchaseOrderService.API.Models;

namespace PurchaseOrderService.API.Services
{
    public sealed class PurchaseOrderEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly IHostEnvironment _environment;
        private readonly PurchaseOrderPdfRenderer _pdfRenderer;
        private readonly ILogger<PurchaseOrderEmailService> _logger;

        public PurchaseOrderEmailService(
            IConfiguration configuration,
            IHostEnvironment environment,
            ILogger<PurchaseOrderEmailService> logger)
        {
            _configuration = configuration;
            _environment = environment;
            _pdfRenderer = new PurchaseOrderPdfRenderer();
            _logger = logger;
        }

        public async Task SendAsync(
            PurchaseOrderResponseDto order,
            PurchaseBranchLookup branch,
            string vendorEmail,
            string? actorId,
            CancellationToken cancellationToken)
        {
            var host = _configuration["InvoiceEmail:Host"];
            var userName = _configuration["InvoiceEmail:UserName"];
            var password = _configuration["InvoiceEmail:Password"];
            if (string.IsNullOrWhiteSpace(password) && _environment.IsDevelopment())
            {
                password = new ConfigurationBuilder()
                    .AddUserSecrets<PurchaseOrderEmailService>(optional: true)
                    .Build()["InvoiceEmail:Password"];
            }
            var fromAddress = _configuration["InvoiceEmail:FromAddress"];
            var port = _configuration.GetValue<int?>("InvoiceEmail:Port") ?? 587;

            if (string.IsNullOrWhiteSpace(host) ||
                string.IsNullOrWhiteSpace(userName) ||
                string.IsNullOrWhiteSpace(password) ||
                string.IsNullOrWhiteSpace(fromAddress))
            {
                throw new InvalidOperationException(
                    "Purchase order email is not configured. Check the SMTP settings for PurchaseOrderService.API.");
            }

            var recipient = new MailAddress(vendorEmail.Trim()).Address;
            var sender = new MailAddress(fromAddress.Trim()).Address;
            var companyName = string.IsNullOrWhiteSpace(branch.CompanyName)
                ? branch.Name
                : branch.CompanyName;
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(companyName, sender));
            message.To.Add(MailboxAddress.Parse(recipient));
            message.Subject = $"Purchase order {order.PurchaseOrderNumber} from {companyName}";

            var body = new BodyBuilder
            {
                TextBody = $"Hello,\n\nPlease find purchase order {order.PurchaseOrderNumber} attached. " +
                    $"The total is {order.Currency} {order.GrandTotal:N2}.\n\n" +
                    $"Regards,\n{companyName}"
            };
            var safeNumber = order.PurchaseOrderNumber!
                .Replace('/', '-')
                .Replace('\\', '-');
            body.Attachments.Add(
                $"Purchase-Order-{safeNumber}.pdf",
                _pdfRenderer.Render(order, branch),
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
                _logger.LogWarning(exception, "SMTP disconnect failed after sending purchase order {OrderId}", order.Id);
            }

            _logger.LogInformation(
                "Purchase order {OrderId} emailed to {Recipient} by {ActorId}",
                order.Id,
                recipient,
                actorId ?? "unavailable");
        }
    }
}
