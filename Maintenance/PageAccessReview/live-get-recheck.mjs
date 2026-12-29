import https from "node:https";
import { writeFile } from "node:fs/promises";

// Anonymous GET-only check; bodies are discarded. Never replays real user sessions.
const cases = [
    ["Sales report", 7173, "/api/sales-reports"],
    ["Expense report", 7128, "/api/expense-reports"],
    ["Organization profiles", 7173, "/api/organization-profiles"],
    ["Invoice payment summary", 7173, "/api/sales-invoices/1/payments"],
    ["Invoice tax choices", 7173, "/api/sales-invoices/tax-settings?branch=Turbhe&invoiceDate=2026-12-01"],
    ["Quotation tax choices", 7280, "/api/sales-estimates/tax-settings?branch=Turbhe&estimateDate=2026-12-01"],
    ["Bill tax choices", 7193, "/api/bills/tax-settings?branch=Turbhe&billDate=2026-12-01"],
    ["Branch directory", 7173, "/api/branches"],
    ["Role directory", 7198, "/api/role"],
    ["Active role directory", 7198, "/api/role/active"],
    ["Role statuses", 7198, "/api/role/statuses"],
    ["Role detail", 7198, "/api/role/1"],
    ["Payment maintenance", 7051, "/api/bank-transactions/payment-sync"],
    ["Vendor list", 7179, "/api/vendors"],
    ["Customer payments", 7173, "/api/sales-invoices/payments"],
    ["Statement client lookup", 7173, "/api/customer-statements/clients"],
    ["Financial report", 7017, "/api/financial-reports?companyId=1&from=2026-12-01&to=2026-12-29"],
    ["Trial balance", 7017, "/api/trial-balance?companyId=1&from=2026-12-01&to=2026-12-29"],
    ["Aging report", 7017, "/api/aging-reports?asOf=2026-12-29"],
    ["Reconciliation report", 7017, "/api/reconciliation-reports?companyId=1&from=2026-12-01&to=2026-12-29"],
    ["Expense account lookup", 7128, "/api/expenses/bank-accounts?companyId=1"],
    ["Bank transfer detail", 7051, "/api/bank-transfers/1"],
    ["Cash On Hand", 7128, "/api/expenses/petty-cash/summary?companyId=1&currency=INR&month=2026-12"]
];
function read([label, port, path])
{
    return new Promise(resolve =>
    {
        const request = https.get({ hostname: "localhost", port, path, rejectUnauthorized: false, timeout: 15000 }, response =>
        {
            response.resume();
            response.on("end", () => resolve({ label, status: response.statusCode }));
        });
        request.on("timeout", () => request.destroy(new Error("timeout")));
        request.on("error", error => resolve({ label, error: error.code || error.message }));
    });
}
const results = [];
for (let index = 0; index < cases.length; index += 3)
{
    results.push(...await Promise.all(cases.slice(index, index + 3).map(read)));
}
await writeFile("tmp/code-review/role-recheck-live-reads.json", JSON.stringify(results, null, 2));
console.log(`${results.filter(row => row.status === 401).length}/${results.length} protected live GETs rejected anonymous requests.`);
for (const result of results.filter(row => row.status !== 401))
{
    console.log(result);
    process.exitCode = 1;
}
