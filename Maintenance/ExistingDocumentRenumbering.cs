using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Finance.Maintenance
{
    public static class ExistingDocumentRenumbering
    {
        private sealed record Definition(string Kind, string Table, string Number, string Date);
        public sealed record Mapping(string Kind, int Id, string OldNumber, string NewNumber);
        public sealed record Patch(string Table, int Id, string Column, string? Before, string After);
        public sealed record Plan(string BaselineHash, List<Mapping> Mappings, List<Patch> Patches,
            SortedDictionary<string, int> Counters);

        private static readonly Definition[] Definitions =
        [
            new("INV", "sales.SalesInvoices", "InvoiceNumber", "InvoiceDate"),
            new("EST", "estimates.SalesEstimates", "EstimateNumber", "EstimateDate"),
            new("CN", "sales.SalesCreditNotes", "CreditNoteNumber", "CreditNoteDate"),
            new("PAY", "sales.SalesInvoicePayments", "PaymentNumber", "PaymentDate"),
            new("PO", "purchases.PurchaseOrders", "PurchaseOrderNumber", "OrderDate"),
            new("BILL", "purchases.Bills", "BillNumber", "BillDate"),
            new("VC", "purchases.VendorCredits", "VendorCreditNumber", "CreditDate"),
            new("PM", "purchases.PaymentsMade", "PaymentNumber", "PaymentDate")
        ];

        private static readonly string[] RelatedTables =
        [
            "amnikon.Branches", "dbo.DocumentNumberCounters", "purchases.VendorCreditApplications",
            "banking.PaymentBankingLinks", "banking.BankTransactions",
            "accounting.JournalEntries", "accounting.JournalEntryLines"
        ];

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static async Task ExecuteAsync(SqlConnection connection, string folder, string mode, bool prefixesOnly = false)
        {
            if (mode is not ("prepare" or "verify" or "apply"))
            {
                throw new ArgumentException("Use prepare, verify, or apply.");
            }
            Directory.CreateDirectory(folder);
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync();
            }
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DECLARE @result int;
                    EXEC @result=sys.sp_getapplock @Resource=N'Finance.ExistingDocumentRenumbering',
                        @LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=15000;
                    IF @result < 0 THROW 51000, 'Could not acquire the document renumbering lock.', 1;
                    """;
                await command.ExecuteNonQueryAsync();
            }
            var before = await SnapshotAsync(connection, transaction);
            var plan = BuildPlan(before, prefixesOnly);
            var planPath = Path.Combine(folder, "renumbering-plan.json");

            if (mode == "prepare")
            {
                if (File.Exists(planPath))
                {
                    throw new InvalidOperationException("Refusing to replace an existing renumbering backup.");
                }
                await File.WriteAllTextAsync(Path.Combine(folder, "before-backup.json"), JsonSerializer.Serialize(before, JsonOptions));
                await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan, JsonOptions));
                var csv = new StringBuilder("Document type,Record ID,Old number,New number\r\n");
                foreach (var mapping in plan.Mappings)
                {
                    csv.AppendLine($"{mapping.Kind},{mapping.Id},{mapping.OldNumber},{mapping.NewNumber}");
                    Console.WriteLine($"{mapping.Kind} {mapping.Id}: {mapping.OldNumber} -> {mapping.NewNumber}");
                }
                await File.WriteAllTextAsync(Path.Combine(folder, "old-to-new-numbers.csv"), csv.ToString());
                await transaction.RollbackAsync();
                Console.WriteLine($"Prepared {plan.Mappings.Count} number changes and {plan.Patches.Count} field updates; no data changed.");
                return;
            }

            var approvedPlan = JsonSerializer.Deserialize<Plan>(await File.ReadAllTextAsync(planPath), JsonOptions)!;
            if (JsonSerializer.Serialize(plan) != JsonSerializer.Serialize(approvedPlan))
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "changed-since-prepare.json"), JsonSerializer.Serialize(before, JsonOptions));
                throw new InvalidOperationException("The saved data changed after preparing the plan. Prepare a fresh backup before continuing.");
            }
            foreach (var batch in plan.Patches.Chunk(300))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var sql = new StringBuilder();
                for (var index = 0; index < batch.Length; index++)
                {
                    var patch = batch[index];
                    sql.AppendLine($"UPDATE {Quote(patch.Table)} SET [{patch.Column}]=@after{index} WHERE Id=@id{index} AND (([{patch.Column}]=@before{index}) OR ([{patch.Column}] IS NULL AND @before{index} IS NULL)); IF @@ROWCOUNT <> 1 THROW 51000, 'A renumbered record changed unexpectedly.', 1;");
                    command.Parameters.Add("@after" + index, SqlDbType.NVarChar, -1).Value = patch.After;
                    command.Parameters.Add("@before" + index, SqlDbType.NVarChar, -1).Value = (object?)patch.Before ?? DBNull.Value;
                    command.Parameters.Add("@id" + index, SqlDbType.Int).Value = patch.Id;
                }
                command.CommandText = sql.ToString();
                await command.ExecuteNonQueryAsync();
            }
            foreach (var (scope, lastNumber) in plan.Counters)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE dbo.DocumentNumberCounters SET LastNumber=@last WHERE ScopeKey=@scope;
                    IF @@ROWCOUNT=0 INSERT dbo.DocumentNumberCounters(ScopeKey,LastNumber) VALUES(@scope,@last);
                    """;
                command.Parameters.Add("@scope", SqlDbType.NVarChar, 40).Value = scope;
                command.Parameters.Add("@last", SqlDbType.Int).Value = lastNumber;
                await command.ExecuteNonQueryAsync();
            }
            var after = await SnapshotAsync(connection, transaction);
            VerifyChanges(before, after, plan);
            var rerun = BuildPlan(after, prefixesOnly);
            if (rerun.Mappings.Count != 0 || rerun.Patches.Count != 0)
            {
                throw new InvalidOperationException("Renumbering was not idempotent or linked references remain outdated.");
            }

            if (mode == "verify")
            {
                await transaction.RollbackAsync();
                Console.WriteLine($"Verified {plan.Mappings.Count} renamed documents, linked references, counters and unchanged financial data; transaction rolled back.");
            }
            else
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "after-verified.json"), JsonSerializer.Serialize(after, JsonOptions));
                await transaction.CommitAsync();
                await File.WriteAllTextAsync(Path.Combine(folder, "committed.txt"), DateTimeOffset.UtcNow.ToString("O"));
                Console.WriteLine($"Committed {plan.Mappings.Count} document number changes and {plan.Patches.Count} field updates. Financial values and record counts are unchanged.");
            }
        }

        private static async Task<SortedDictionary<string, JsonElement[]>> SnapshotAsync(SqlConnection connection, SqlTransaction transaction)
        {
            var result = new SortedDictionary<string, JsonElement[]>(StringComparer.Ordinal);
            foreach (var table in Definitions.Select(definition => definition.Table).Concat(RelatedTables))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.Parameters.Add("@table", SqlDbType.NVarChar, 200).Value = table;
                command.CommandText = "SELECT OBJECT_ID(@table, 'U')";
                var exists = await command.ExecuteScalarAsync();
                if (exists == null || exists == DBNull.Value)
                {
                    if (Definitions.Any(definition => definition.Table == table) || table is "amnikon.Branches" or "dbo.DocumentNumberCounters")
                    {
                        throw new InvalidOperationException("Required numbering table is unavailable: " + table);
                    }
                    continue;
                }
                command.Parameters.Clear();
                var order = table == "dbo.DocumentNumberCounters" ? "ScopeKey" : "Id";
                command.CommandText = $"SELECT * FROM {Quote(table)} WITH (UPDLOCK,HOLDLOCK) ORDER BY [{order}] FOR JSON PATH,INCLUDE_NULL_VALUES";
                var text = new StringBuilder();
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        text.Append(reader.GetString(0));
                    }
                }
                result[table] = JsonSerializer.Deserialize<JsonElement[]>(text.Length == 0 ? "[]" : text.ToString())!;
            }
            return result;
        }

        private static string Prefix(string kind)
        {
            return kind switch
            {
                "EST" => "QTN",
                "CN" => "CDN",
                "PO" => "PUR",
                "VC" => "VCN",
                "PM" => "PMT",
                _ => kind
            };
        }

        internal static Plan BuildPlan(SortedDictionary<string, JsonElement[]> tables, bool prefixesOnly)
        {
            // A shared banking worker can update retry scheduling between maintenance steps.
            // Business fields and every other value still participate in the stale-plan check.
            var comparable = tables.ToDictionary(entry => entry.Key, entry => entry.Value.Select(row =>
                row.EnumerateObject().Where(property => entry.Key != "banking.PaymentBankingLinks" ||
                    property.Name is not ("UpdatedAtUtc" or "NextAttemptAtUtc"))
                    .ToDictionary(property => property.Name, property => property.Value)).ToArray());
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(comparable))));
            var counters = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in tables["dbo.DocumentNumberCounters"])
            {
                counters.Add(Text(row, "ScopeKey")!, row.GetProperty("LastNumber").GetInt32());
            }
            foreach (var (scope, lastNumber) in counters.ToArray())
            {
                var separator = scope.IndexOf('-');
                if (separator > 0)
                {
                    var newScope = Prefix(scope[..separator]) + scope[separator..];
                    counters[newScope] = Math.Max(counters.GetValueOrDefault(newScope), lastNumber);
                }
            }
            var branches = tables["amnikon.Branches"].ToDictionary(row => Text(row, "Name")!, row => Text(row, "InvoiceNumberPrefix"), StringComparer.OrdinalIgnoreCase);
            var documents = new List<(Definition Definition, JsonElement Row, string Scope, DateOnly Date)>();
            foreach (var definition in Definitions)
            {
                foreach (var row in tables[definition.Table])
                {
                    var number = Text(row, definition.Number);
                    if (string.IsNullOrWhiteSpace(number))
                    {
                        continue;
                    }
                    var branch = definition.Kind is "PAY" or "CN"
                        ? Text(Find(tables, "sales.SalesInvoices", row.GetProperty("SalesInvoiceId").GetInt32()), "Branch")!
                        : Text(row, "Branch")!;
                    if (!branches.TryGetValue(branch, out var code) || string.IsNullOrWhiteSpace(code) ||
                        code.Length > 10 || code.Any(character => !char.IsAsciiLetterOrDigit(character)))
                    {
                        throw new InvalidOperationException("A numbered document has no valid configured branch code: " + definition.Kind + "/" + row.GetProperty("Id"));
                    }
                    var date = DateOnly.Parse(Text(row, definition.Date)!, CultureInfo.InvariantCulture);
                    var prefix = Prefix(definition.Kind);
                    var valid = Regex.Match(number, $"^{prefix}-[A-Za-z0-9]{{1,10}}-[0-9]{{4}}-([0-9]{{6}})$", RegexOptions.CultureInvariant);
                    if (valid.Success)
                    {
                        var scope = number[..number.LastIndexOf('-')];
                        counters[scope] = Math.Max(counters.GetValueOrDefault(scope), int.Parse(valid.Groups[1].Value, CultureInfo.InvariantCulture));
                        continue;
                    }
                    if (prefixesOnly)
                    {
                        if (!Regex.IsMatch(number, $"^{definition.Kind}-[A-Za-z0-9]{{1,10}}-[0-9]{{4}}-[0-9]{{6}}$", RegexOptions.CultureInvariant))
                        {
                            throw new InvalidOperationException("Prefix-only updates require an existing branch/year/six-digit sequence: " + number);
                        }
                        var existingScope = number[..number.LastIndexOf('-')];
                        documents.Add((definition, row, prefix + existingScope[definition.Kind.Length..], date));
                    }
                    else
                    {
                        documents.Add((definition, row, $"{prefix}-{code}-{date.Year:D4}", date));
                    }
                }
            }
            var mappings = new List<Mapping>();
            var patches = new Dictionary<(string Table, int Id, string Column), Patch>();
            void Set(string table, JsonElement row, string column, string? value)
            {
                if (value == null || value == Text(row, column))
                {
                    return;
                }
                var id = row.GetProperty("Id").GetInt32();
                patches[(table, id, column)] = new Patch(table, id, column, Text(row, column), value);
            }
            foreach (var (definition, row, scope, _) in documents.OrderBy(document => document.Scope, StringComparer.Ordinal)
                .ThenBy(document => document.Date).ThenBy(document => document.Row.GetProperty("Id").GetInt32()))
            {
                var original = Text(row, definition.Number)!;
                var next = prefixesOnly
                    ? int.Parse(original[(original.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture)
                    : checked(counters.GetValueOrDefault(scope) + 1);
                if (next > 999999)
                {
                    throw new InvalidOperationException("The renumbering sequence exceeds six digits.");
                }
                counters[scope] = Math.Max(counters.GetValueOrDefault(scope), next);
                var number = $"{scope}-{next:D6}";
                var id = row.GetProperty("Id").GetInt32();
                mappings.Add(new Mapping(definition.Kind, id, Text(row, definition.Number)!, number));
                Set(definition.Table, row, definition.Number, number);
            }
            foreach (var definition in Definitions)
            {
                var proposed = tables[definition.Table].Select(row =>
                {
                    var key = (definition.Table, row.GetProperty("Id").GetInt32(), definition.Number);
                    return patches.TryGetValue(key, out var patch) ? patch.After : Text(row, definition.Number);
                }).Where(number => !string.IsNullOrEmpty(number)).ToList();
                if (proposed.Distinct(StringComparer.OrdinalIgnoreCase).Count() != proposed.Count)
                {
                    throw new InvalidOperationException("The prefix change would duplicate a document number in " + definition.Table);
                }
            }
            var byId = mappings.ToDictionary(mapping => (mapping.Kind, mapping.Id), mapping => mapping.NewNumber);
            string? Number(string kind, int id)
            {
                if (byId.TryGetValue((kind, id), out var replacement))
                {
                    return replacement;
                }
                var definition = Definitions.Single(entry => entry.Kind == kind);
                return Text(Find(tables, definition.Table, id), definition.Number);
            }
            void Linked(string table, string column, string foreignKey, string kind)
            {
                if (!tables.TryGetValue(table, out var rows))
                {
                    return;
                }
                foreach (var row in rows)
                {
                    if (row.TryGetProperty(foreignKey, out var id) && id.ValueKind == JsonValueKind.Number)
                    {
                        Set(table, row, column, Number(kind, id.GetInt32()));
                    }
                }
            }
            Linked("sales.SalesInvoices", "SourceEstimateNumber", "SourceEstimateId", "EST");
            Linked("purchases.Bills", "SourcePurchaseOrderNumber", "SourcePurchaseOrderId", "PO");
            Linked("purchases.PaymentsMade", "BillNumber", "BillId", "BILL");
            Linked("purchases.VendorCreditApplications", "BillNumber", "BillId", "BILL");
            Linked("purchases.VendorCreditApplications", "VendorCreditNumber", "VendorCreditId", "VC");
            if (tables.TryGetValue("banking.PaymentBankingLinks", out var links))
            {
                foreach (var row in links)
                {
                    var kind = Text(row, "Source") switch { "Received" => "PAY", "Made" => "PM", _ => null };
                    if (kind != null)
                    {
                        Set("banking.PaymentBankingLinks", row, "PaymentNumber", Number(kind, row.GetProperty("SourcePaymentId").GetInt32()));
                    }
                }
            }
            var tokens = mappings.ToDictionary(mapping => mapping.OldNumber, mapping => mapping.NewNumber, StringComparer.Ordinal);
            foreach (var mapping in mappings.Where(entry => entry.Kind == "PAY"))
            {
                tokens.TryAdd($"PAY-{mapping.Id:D6}", mapping.NewNumber);
            }
            var tokenPattern = tokens.Count == 0 ? null : new Regex(
                @"(?<![A-Za-z0-9/-])(?:" + string.Join("|", tokens.Keys.OrderByDescending(key => key.Length).Select(Regex.Escape)) + @")(?![A-Za-z0-9/-])",
                RegexOptions.CultureInvariant);
            void ReplaceText(string table, params string[] columns)
            {
                if (tokenPattern == null || !tables.TryGetValue(table, out var rows))
                {
                    return;
                }
                foreach (var row in rows)
                {
                    foreach (var column in columns)
                    {
                        if (patches.ContainsKey((table, row.GetProperty("Id").GetInt32(), column)))
                        {
                            continue;
                        }
                        var original = Text(row, column);
                        if (original != null)
                        {
                            Set(table, row, column, tokenPattern.Replace(original, match => tokens[match.Value]));
                        }
                    }
                }
            }
            ReplaceText("accounting.JournalEntries", "SourceDocumentNumber", "Reference", "Narration");
            ReplaceText("accounting.JournalEntryLines", "Description");
            ReplaceText("banking.BankTransactions", "Reference", "Description", "Notes");
            if (tables.TryGetValue("accounting.JournalEntries", out var journals))
            {
                foreach (var row in journals)
                {
                    var kind = Text(row, "Source") switch
                    {
                        "SalesInvoice" => "INV", "SalesCreditNote" => "CN", "PaymentReceived" => "PAY",
                        "PurchaseBill" => "BILL", "PaymentMade" => "PM", _ => null
                    };
                    if (kind != null && int.TryParse(Text(row, "SourceDocumentId"), out var id))
                    {
                        Set("accounting.JournalEntries", row, "SourceDocumentNumber", Number(kind, id));
                    }
                }
            }
            return new Plan(hash, mappings, patches.Values.OrderBy(patch => patch.Table, StringComparer.Ordinal)
                .ThenBy(patch => patch.Id).ThenBy(patch => patch.Column, StringComparer.Ordinal).ToList(), counters);
        }

        private static void VerifyChanges(SortedDictionary<string, JsonElement[]> before, SortedDictionary<string, JsonElement[]> after, Plan plan)
        {
            var patches = plan.Patches.ToDictionary(patch => (patch.Table, patch.Id, patch.Column));
            foreach (var (table, rows) in before.Where(entry => entry.Key != "dbo.DocumentNumberCounters"))
            {
                if (rows.Length != after[table].Length)
                {
                    throw new InvalidOperationException("A record count changed in " + table);
                }
                foreach (var row in rows)
                {
                    var id = row.GetProperty("Id").GetInt32();
                    var updated = Find(after, table, id);
                    foreach (var property in row.EnumerateObject())
                    {
                        if (property.Name == "RowVersion")
                        {
                            continue;
                        }
                        if (patches.TryGetValue((table, id, property.Name), out var patch))
                        {
                            if (Text(updated, property.Name) != patch.After)
                            {
                                throw new InvalidOperationException("A planned reference update failed.");
                            }
                        }
                        else if (property.Value.GetRawText() != updated.GetProperty(property.Name).GetRawText())
                        {
                            throw new InvalidOperationException($"An unrelated value changed: {table}/{id}/{property.Name}");
                        }
                    }
                }
            }
            foreach (var row in after["dbo.DocumentNumberCounters"])
            {
                if (plan.Counters[Text(row, "ScopeKey")!] != row.GetProperty("LastNumber").GetInt32())
                {
                    throw new InvalidOperationException("Counter verification failed.");
                }
            }
        }

        private static JsonElement Find(SortedDictionary<string, JsonElement[]> tables, string table, int id)
        {
            return tables[table].Single(row => row.GetProperty("Id").GetInt32() == id);
        }

        private static string? Text(JsonElement row, string property)
        {
            return row.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
                ? value.GetString()
                : null;
        }

        private static string Quote(string table)
        {
            return string.Join(".", table.Split('.').Select(part => "[" + part + "]"));
        }
    }
}
