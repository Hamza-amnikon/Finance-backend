using MimeKit;
using SparkFinance.Documents;

internal static class PdfAttachmentNameChecks
{
    public static void Run()
    {
        foreach (var (type, number, expected) in new[]
        {
            ("Invoice", "INV-02-2026-000004", "Invoice-INV-02-2026-000004.pdf"),
            ("Quotation", "QTN-02-2026-000004", "Quotation-QTN-02-2026-000004.pdf"),
            ("Payment Receipt", "PAY-02-2026-000006", "Payment-Receipt-PAY-02-2026-000006.pdf"),
            ("Credit Note", "CDN-02-2026-000003", "Credit-Note-CDN-02-2026-000003.pdf"),
            ("Purchase Order", "PUR-02-2026-000003", "Purchase-Order-PUR-02-2026-000003.pdf"),
            ("Bill", "BILL-02-2026-000003", "Bill-BILL-02-2026-000003.pdf"),
            ("Vendor Credit", "VCN-02-2026-000002", "Vendor-Credit-VCN-02-2026-000002.pdf"),
            ("Payment Made", "PMT-02-2026-000001", "Payment-Made-PMT-02-2026-000001.pdf"),
            ("Expense", "EXP-000001", "Expense-EXP-000001.pdf"),
            ("Expense Claim", "CLM-000001", "Expense-Claim-CLM-000001.pdf")
        })
        {
            var filename = PdfAttachmentName.Create(type, number);
            Check(filename == expected, type + " filename contains its document type and number");
            var body = new BodyBuilder();
            body.Attachments.Add(filename, "%PDF-1.7"u8.ToArray(), ContentType.Parse("application/pdf"));
            var message = new MimeMessage { Body = body.ToMessageBody() };
            using var stream = new MemoryStream();
            message.WriteTo(stream);
            stream.Position = 0;
            var reloaded = MimeMessage.Load(stream);
            Check(((MimePart)reloaded.Attachments.Single()).FileName == expected,
                "Email MIME serialization preserves " + type + " attachment filename");
        }

        Check(PdfAttachmentName.Create(" Invoice ", " INV/02\\2026:000004 ") ==
            "Invoice-INV-02-2026-000004.pdf", "Legacy number separators are safe in email filenames");
        Check(!PdfAttachmentName.Create("Invoice", "../INV\r\n-001").Any(char.IsControl),
            "Control characters cannot enter attachment filenames");
        foreach (var number in new[] { "", " ", "../" })
        {
            try
            {
                PdfAttachmentName.Create("Invoice", number);
            }
            catch (ArgumentException)
            {
                Check(true, "A missing or unusable document number cannot create a generic filename");
                continue;
            }

            throw new InvalidOperationException("An unusable document number was accepted.");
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
}
