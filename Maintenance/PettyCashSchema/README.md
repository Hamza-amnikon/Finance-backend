Cash On Hand is a management tracker, separate from the accounting Cash on Hand ledger balance.

Mark a New Expense as Cash On Hand funding and record it to add funds. Ordinary expenses and drafts are excluded. The original expense follows its existing cash posting path; flagged bank-paid funding posts one expense journal when its bank movement is posted. Existing source journals and payment links prevent duplicate funding postings.

Tracker spending writes only to `expenses.PettyCashSpendings` (and the audit trail). It never creates another expense, bank transaction or journal. Voids preserve spending history and restore the available balance. Monthly opening equals all prior recorded funding minus all prior active spending, separated by company and original currency.

Funding and spending share a transaction-owned SQL Server application lock. Running balances are checked by date. Overspending, consuming future funding, invalid currency precision, and voiding needed funding are rejected. Request IDs make spending retries idempotent. Receipt upload uses row versions.

Verification:

```powershell
dotnet run --project ExpenseService.Tests -- --petty-cash-checks
dotnet run --project BankingService.Tests -- --cash-expense-checks
dotnet run --project BankingService.Tests
```

These checks create and delete isolated LocalDB databases. They never add test financial records to SparkFinance.

The schema utility defaults to inspection. `--apply` permits only the tracker migration and two reviewed idempotent PaymentMode column prerequisites. It reports financial record counts before and after, and does not create funding or spending records.
