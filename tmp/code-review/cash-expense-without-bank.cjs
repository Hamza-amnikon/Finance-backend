const fs = require("node:fs");
const file = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend/src/Admin/expenses management/expenses/ExpenseForm.jsx";
let source = fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");
function replace(before, after)
{
    if (!source.includes(before))
    {
        throw new Error("Expected form code missing: " + before);
    }
    source = source.replace(before, after);
}
replace('bankAccountId: expense.bankAccountId || "",', 'bankAccountId: expense.paymentMode === "Cash" ? "" : expense.bankAccountId || "",');
replace('    const [enteredBankAmount, setEnteredBankAmount] = useState(null);', '    const isCash = value.paymentMode === "Cash";\n    const [enteredBankAmount, setEnteredBankAmount] = useState(null);');
replace('        if (name === "amount")', '        if (name === "amount" || name === "paymentMode")');
replace('            return changed;\n        });', '            if (name === "paymentMode" && next === "Cash")\n            {\n                changed.bankAccountId = "";\n            }\n            return changed;\n        });');
replace('if (requestedStatus === "Recorded" && !value.bankAccountId)', 'if (requestedStatus === "Recorded" && !isCash && !value.bankAccountId)');
replace('const actualBankDebit = value.bankAccountId', 'const actualBankDebit = !isCash && value.bankAccountId');
replace('if (value.bankAccountId &&\n            (actualBankDebit', 'if (!isCash && value.bankAccountId &&\n            (actualBankDebit');
replace('bankAccountId: value.bankAccountId ? Number(value.bankAccountId) : null,', 'bankAccountId: !isCash && value.bankAccountId ? Number(value.bankAccountId) : null,');
replace('                            label="Payment mode"\n                            required', '                            label="Payment mode"\n                            sx={{ gridColumn: isCash ? "1 / -1" : "auto" }}\n                            required');
const start = source.indexOf('                        <TextField\n                            select\n                            label="Paid from"');
const end = source.indexOf('                        </TextField>', start) + '                        </TextField>'.length;
if (start < 0 || end < start)
{
    throw new Error("Paid from field missing.");
}
const field = source.slice(start, end).split("\n").map(line => "    " + line).join("\n");
source = source.slice(0, start) + '                        {!isCash && (\n' + field + '\n                        )}' + source.slice(end);
replace('disabled={busy || !!value.bankAccountId}', 'disabled={busy || (!isCash && !!value.bankAccountId)}');
replace('{value.bankAccountId && (', '{!isCash && value.bankAccountId && (');
fs.writeFileSync(file, source);
console.log("Cash expenses hide bank fields and send no bank account or bank debit.");
