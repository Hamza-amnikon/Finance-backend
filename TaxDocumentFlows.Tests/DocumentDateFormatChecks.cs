using System.Globalization;
using System.Reflection;

internal static class DocumentDateFormatChecks
{
    public static void Run()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (var renderer in new[]
            {
                typeof(SalesInvoiceService.API.Services.InvoicePdfRenderer),
                typeof(PurchaseOrderService.API.Services.PurchaseOrderPdfRenderer),
                typeof(BillService.API.Services.BillPdfRenderer)
            })
            {
                var format = renderer.GetMethod("Date", BindingFlags.NonPublic | BindingFlags.Static)
                    ?? throw new InvalidOperationException("Missing document date formatter.");
                var result = format.Invoke(null, [new DateOnly(2026, 12, 16)]) as string;
                if (result != "16 Dec 2026" ||
                    (string?)format.Invoke(null, [new DateOnly(2026, 1, 1)]) != "01 Jan 2026")
                {
                    throw new InvalidOperationException("Unexpected date display in " + renderer.Name);
                }
                Console.WriteLine("PASS: " + renderer.Name + " uses DD MMM YYYY with English month names.");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
