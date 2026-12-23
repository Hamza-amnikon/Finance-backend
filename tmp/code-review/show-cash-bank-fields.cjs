const fs = require("node:fs");
const file = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend/src/Admin/expenses management/expenses/ExpenseForm.jsx";
let source = fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");
function replace(before, after)
{
    if (!source.includes(before))
    {
        throw new Error("Expected expense form source missing: " + before);
    }
    source = source.replace(before, after);
}
replace('                            sx={{ gridColumn: isCash ? "1 / -1" : "auto" }}\n', '');
const start = source.indexOf('                        {!isCash && (\n                            <TextField\n                                select\n                                label="Paid from"');
const end = source.indexOf('                        )}', start);
if (start < 0 || end < 0)
{
    throw new Error("Paid from visibility guard missing.");
}
let field = source.slice(start + '                        {!isCash && (\n'.length, end)
    .split("\n").map(line => line.startsWith("    ") ? line.slice(4) : line).join("\n");
field = field.replace('                            disabled={busy}', '                            disabled={busy || isCash}');
field = field.replace('                                companyAccounts.length', '                                isCash\n                                    ? "Not applicable for Cash payments"\n                                    : companyAccounts.length');
source = source.slice(0, start) + field + source.slice(end + '                        )}\n'.length);
replace('{!isCash && value.bankAccountId && (', '{(isCash || value.bankAccountId) && (');
replace('                                value={bankAmount}\n                                disabled={busy}', '                                value={isCash ? "" : bankAmount}\n                                disabled={busy || isCash}');
replace('                                helperText="Filled from the expense amount. You can edit it."\n                                required', '                                helperText={isCash ? "Not applicable for Cash payments" : "Filled from the expense amount. You can edit it."}\n                                required={!isCash}');
fs.writeFileSync(file, source);
console.log("Bank fields are visible and marked not applicable for Cash.");
