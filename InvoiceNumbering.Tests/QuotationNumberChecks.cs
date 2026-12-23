using System.Text.Json;
using System.Text.Json.Nodes;
using Finance.Maintenance;

internal static class QuotationNumberChecks
{
    public static void Run()
    {
        var tables = new SortedDictionary<string, JsonElement[]>(StringComparer.Ordinal);
        foreach (var table in new[]
        {
            "sales.SalesInvoices", "estimates.SalesEstimates", "sales.SalesCreditNotes",
            "sales.SalesInvoicePayments", "purchases.PurchaseOrders", "purchases.Bills",
            "purchases.VendorCredits", "purchases.PaymentsMade"
        })
        {
            tables[table] = [];
        }

        tables["amnikon.Branches"] = Rows("""
            [{"Id":1,"Name":"Branch","InvoiceNumberPrefix":"02"}]
            """);
        tables["dbo.DocumentNumberCounters"] = Rows("""
            [{"ScopeKey":"EST-02-2026","LastNumber":12},
             {"ScopeKey":"QTN-02-2026","LastNumber":20}]
            """);
        tables["estimates.SalesEstimates"] = Rows("""
            [{"Id":1,"EstimateNumber":"EST-02-2026-000004","Branch":"Branch","EstimateDate":"2026-12-16","GrandTotal":1000},
             {"Id":2,"EstimateNumber":null,"Branch":"Branch","EstimateDate":"2026-12-16","GrandTotal":2000},
             {"Id":3,"EstimateNumber":"QTN-02-2026-000005","Branch":"Branch","EstimateDate":"2026-12-16","GrandTotal":3000}]
            """);
        tables["sales.SalesInvoices"] = Rows("""
            [{"Id":1,"InvoiceNumber":"INV-02-2026-000001","Branch":"Branch","InvoiceDate":"2026-12-16", "SourceEstimateId":1,"SourceEstimateNumber":"EST-02-2026-000004","GrandTotal":1000}]
            """);

        var original = JsonSerializer.Serialize(tables);
        var plan = ExistingDocumentRenumbering.BuildPlan(tables, true);
        Check(plan.Mappings.Count == 1 && plan.Mappings[0].NewNumber == "QTN-02-2026-000004",
            "Quotation prefix changes preserve branch, year and sequence");
        Check(plan.Counters["QTN-02-2026"] == 20,
            "The highest existing sequence is preserved for the next quotation");
        Check(plan.Patches.Any(patch => patch.Column == "SourceEstimateNumber" && patch.After == "QTN-02-2026-000004"),
            "Converted invoices keep their linked quotation number");
        Check(plan.Patches.Count == 2 && original == JsonSerializer.Serialize(tables),
            "Drafts, existing QTN numbers, IDs and financial values are preserved");

        var updated = new SortedDictionary<string, JsonElement[]>(StringComparer.Ordinal);
        foreach (var (table, rows) in tables)
        {
            updated[table] = rows.Select(row =>
            {
                var node = JsonNode.Parse(row.GetRawText())!;
                if (row.TryGetProperty("Id", out var id))
                {
                    foreach (var patch in plan.Patches.Where(patch => patch.Table == table && patch.Id == id.GetInt32()))
                    {
                        node[patch.Column] = patch.After;
                    }
                }

                return JsonSerializer.SerializeToElement(node);
            }).ToArray();
        }

        updated["dbo.DocumentNumberCounters"] = plan.Counters.Select(counter =>
            JsonSerializer.SerializeToElement(new { ScopeKey = counter.Key, LastNumber = counter.Value })).ToArray();
        var rerun = ExistingDocumentRenumbering.BuildPlan(updated, true);
        Check(rerun.Mappings.Count == 0 && rerun.Patches.Count == 0,
            "Repeating the quotation upgrade makes no further changes");

        var collision = JsonNode.Parse(tables["estimates.SalesEstimates"][2].GetRawText())!;
        collision["EstimateNumber"] = "QTN-02-2026-000004";
        tables["estimates.SalesEstimates"][2] = JsonSerializer.SerializeToElement(collision);
        try
        {
            ExistingDocumentRenumbering.BuildPlan(tables, true);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("duplicate"))
        {
            Check(true, "A conflicting QTN number stops the upgrade before writing");
            return;
        }

        throw new InvalidOperationException("A duplicate quotation number was accepted.");
    }

    private static JsonElement[] Rows(string json)
    {
        return JsonSerializer.Deserialize<JsonElement[]>(json)!;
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
