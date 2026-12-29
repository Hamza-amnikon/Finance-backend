# Read-only post-reset balance and setup verification

Checked both Amnikon companies using the real report/ledger/Cash On Hand calculation services and read-only SQL connections. No live sign-in, mutation request, background worker or migration was started by these diagnostics. No browser visual walkthrough was used.

- 59 active posting ledger accounts checked; all opening, debit, credit and closing amounts are zero.
- Profit and loss, balance sheet, cash-flow totals, trial balances (including zero accounts), tax reports, accounting reconciliation amounts and Branch Comparison/dashboard amounts are zero.
- 689 calculated monetary fields were explicitly checked as zero. FX rate metadata was excluded from the zero-amount assertion.
- Cash On Hand added, spent, remaining and carry-forward amounts are zero for both companies, for the current and following month. All-company summary amounts are also zero.
- Sales has no documents or receipts. Expenses and aging have no rows/outstanding balances. Actual frontend summary helpers were checked: expense/aging totals calculate zero; sales has no currency summary cards when there are no records.
- Both retained bank accounts have cleared/unconfigured opening balances. Their balance-card UI prompts for an opening balance instead of calculating or displaying numeric balances. They were not counted among the verified zero monetary fields.
- Accounting Reconciliation retains informational Review checks for missing source/document coverage and missing completed bank statements. The monetary differences are zero; no statements exist after the reset.

## Preserved setup

- All core setup hashes match the preserved reset baseline (bank opening balances/dates were intentionally cleared by the reset).
- Users, roles, page definitions and company/action grants still match the pre-reset snapshot: 7 users, 6 roles, 37 page definitions and 443 company grants.
- The sole post-reset setup-table hash difference is finance.DailyExchangeRates. The already-running exchange-rate worker automatically updated RateToInr and RetrievedAtUtc after the reset. This verification did not edit rates or settings.
- Fresh technical audit/rate-check events can exist, while business transaction tables remain empty.

Evidence: zero-balance-verification.json, frontend-empty-report-verification.json, post-reset-status.json and zero-check-permission-output.txt.
