using System.Collections;
using System.Reflection;
using BillService.API.Models;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Services;

internal static class IndiaSplitGstPostingChecks
{
    public static void Run()
    {
        var invoiceService = typeof(SalesInvoiceService.API.Services.SalesInvoiceService);
        var billService = typeof(BillService.API.Services.BillService);

        CheckPosting(
            invoiceService,
            SalesInvoiceTaxTreatment.IndiaCgstSgst,
            "OUTPUT_CGST",
            "OUTPUT_SGST");

        CheckPosting(
            typeof(SalesCreditNoteService),
            SalesInvoiceTaxTreatment.IndiaCgstSgst,
            "OUTPUT_CGST",
            "OUTPUT_SGST");

        CheckPosting(
            billService,
            BillTaxTreatment.IndiaCgstSgst,
            "INPUT_CGST",
            "INPUT_SGST");

        CheckPosting(
            invoiceService,
            SalesInvoiceTaxTreatment.IndiaIgst,
            "OUTPUT_IGST");

        CheckPosting(
            billService,
            BillTaxTreatment.IndiaIgst,
            "INPUT_IGST");
    }

    private static void CheckPosting(Type service, object treatment, params string[] expectedKeys)
    {
        var postings = ((IEnumerable)service
            .GetMethod("BuildTaxPostings", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { treatment, 7.125m })!)
            .Cast<object>()
            .ToArray();

        var keys = postings
            .Select(posting => (string)posting.GetType().GetProperty("SystemKey")!
                .GetValue(posting)!)
            .ToArray();

        var total = postings.Sum(posting =>
            (decimal)posting.GetType().GetProperty("Amount")!.GetValue(posting)!);

        if (!keys.SequenceEqual(expectedKeys) || total != 7.125m)
        {
            throw new InvalidOperationException(
                service.Name + " did not post the expected India tax split.");
        }

        Console.WriteLine("PASS: " + service.Name + " posts " + string.Join(" + ", keys));
    }
}
