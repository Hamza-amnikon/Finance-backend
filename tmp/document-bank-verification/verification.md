# Document bank-detail verification

Current profiles from both billing branches contain no account holder, bank name, account number, IBAN or SWIFT/BIC. The current profiles and default invoice notes also contain no retained prior bank values.

- Rendered 14 production React previews using isolated in-memory samples and the current profiles: invoice, quotation, credit note, payment receipt, purchase order, bill and internal payment request for each branch.
- Generated and extracted text from 12 PDFs using the actual server PDF renderers: invoice, quotation, credit note, receipt, purchase order and bill for each branch. None contains a bank-detail block or prior bank values.
- Rendered PDF pages with Poppler and visually inspected representative invoice, quotation, credit note, receipt, purchase-order and bill pages. No bank values or bank-transfer panel remain.
- Receipt templates retain their Receiving Bank column heading; it has an empty/dash value with these sample cash payments. This is a label, not retained bank information.
- Vendor-credit, payments-made, expense and expense-claim detail flows were source reviewed. They do not insert the billing-branch wire-transfer section; stored payment/expense bank references have no existing records after the reset. Those full data-loading pages were not exercised with a saved record.
- Browser-print internal-request PDFs use the same verified preview document markup. Its browser print-to-PDF operation was not separately run.
- No emails were sent, no live business records were created, and no settings were changed during verification. Only local sample artifacts and diagnostic code were produced.

Existing previously downloaded, printed or emailed PDFs cannot change automatically. Reload the application and generate a new file to use the cleared settings.

Evidence: current-profiles.json, preview-verification.json, pdf-text-verification.json and rendered/ in this folder. These are verification samples, not live financial documents.
