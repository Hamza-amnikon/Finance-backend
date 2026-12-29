import assert from "node:assert/strict";
import { readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { createRequire } from "node:module";

const frontend = resolve(process.argv[2]);
const output = resolve("tmp/document-bank-verification");
const require = createRequire(join(frontend, "package.json"));
const React = require("react");
const { renderToStaticMarkup } = require("react-dom/server");
const { createServer } = await import(pathToFileURL(require.resolve("vite")));
const { default: react } = await import(pathToFileURL(require.resolve("@vitejs/plugin-react")));
const profiles = JSON.parse(await readFile(join(output, "current-profiles.json"), "utf8"));
const server = await createServer({
    root: frontend,
    configFile: false,
    plugins: [react()],
    cacheDir: join(output, "vite-cache"),
    server: { middlewareMode: true, watch: null },
    appType: "custom",
    logLevel: "error"
});
const results = [];
const bankPatterns = [/Bank Details for Wire Transfers/i, /Account number\s*:/i, /\bIBAN\b/i, /BIC Code/i, /SWIFT\s*\/\s*BIC/i];
async function render(path, exportName, props, kind, branch)
{
    const module = await server.ssrLoadModule("/src/Admin/" + path);
    const markup = renderToStaticMarkup(React.createElement(module[exportName], props));
    assert.ok(markup.includes("<article"), kind + " rendered its document body");
    for (const pattern of bankPatterns)
    {
        assert.equal(pattern.test(markup), false, `${kind}: a bank details block is still present`);
    }
    const filename = `branch-${branch.id}-${kind}-preview.html`;
    await writeFile(join(output, filename), "<!doctype html><meta charset=utf-8>" + markup);
    results.push({ kind, branchId: branch.id, bankSectionAbsent: true, filename });
}
try
{
    for (const issuer of profiles)
    {
        const currency = issuer.countryCode === "AE" ? "AED" : "INR";
        const date = new Date().toISOString().slice(0, 10);
        const item = { id: 1, lineNumber: 1, serviceName: "Preview verification only", itemName: "Preview verification only", description: "", unit: 3,
            quantity: 1, unitPrice: 0, lineSubTotal: 0, taxAmount: 0, taxRate: 0, lineTotal: 0, discountAmount: 0 };
        const base = { id: 1, issuer, currency, currencyDecimalPlaces: 2, companyName: "Verification recipient", clientName: "Verification customer",
            vendorName: "Verification vendor", contactPerson: "", billingAddress: "Verification sample - not a saved record", shippingAddress: "",
            status: 1, subTotal: 0, discountTotal: 0, taxTotal: 0, grandTotal: 0, items: [item], notes: "Verification sample only",
            branch: issuer.branchName, reference: "", additionalTerms: "", preferredPaymentMode: "Cash" };
        const invoice = { ...base, invoiceNumber: "CHECK-INV-" + issuer.id, invoiceDate: date, dueDate: date };
        await render("sales management/invoices/IssuedInvoice.jsx", "default", {
            invoice, formatDate: value => value || "", formatAmount: value => Number(value || 0).toFixed(2), unitNames: { 3: "Fixed fee" }
        }, "invoice", issuer);
        await render("sales management/estimates/IssuedEstimate.jsx", "default", {
            estimate: { ...base, estimateNumber: "CHECK-QTN-" + issuer.id, estimateDate: date, validUntil: date }, issuer
        }, "quotation", issuer);
        await render("sales management/credit notes/IssuedCreditNote.jsx", "default", {
            creditNote: { ...base, creditNoteNumber: "CHECK-CDN-" + issuer.id, creditNoteDate: date, invoiceNumber: invoice.invoiceNumber }
        }, "credit-note", issuer);
        await render("sales management/payments received/PaymentReceiptDocument.jsx", "default", {
            invoice, payment: { ...base, paymentNumber: "CHECK-PAY-" + issuer.id, invoiceNumber: invoice.invoiceNumber, paymentDate: date,
                paymentMode: "Cash", amount: 0, bankAccountName: "", bankAccountId: null }
        }, "payment-receipt", issuer);
        await render("purchases management/purchase orders/IssuedPurchaseOrder.jsx", "default", {
            order: { ...base, purchaseOrderNumber: "CHECK-PUR-" + issuer.id, orderDate: date, expectedDeliveryDate: date }, issuer
        }, "purchase-order", issuer);
        await render("purchases management/bills/BillDocument.jsx", "default", {
            bill: { ...base, billNumber: "CHECK-BILL-" + issuer.id, billDate: date, dueDate: date }, issuer
        }, "bill", issuer);
        await render("banking management/internal payment requests/InternalPaymentRequestPrint.jsx", "PrintDocument", {
            document: { displayName: "Internal Payment Request", issuer, recipient: { companyName: "Verification recipient", address: "Verification address" },
                transfers: [], request: { ...base, requestDate: date, requiredDate: date, amount: 0, receivedAmount: 0, remainingAmount: 0,
                    lines: [{ id: 1, purpose: "Preview verification only", amount: 0 }] } }
        }, "internal-payment-request", issuer);
    }
    await writeFile(join(output, "preview-verification.json"), JSON.stringify({ renderedPreviews: results.length, results,
        liveRecordsCreated: 0, emailsSent: 0, method: "Production React document components rendered to static HTML with current branch profiles" }, null, 2));
    console.log(`${results.length} rendered previews passed: no bank detail sections with the current profiles.`);
}
finally
{
    await server.close();
}
