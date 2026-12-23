# Cash expense posting and EXP-3 repair

Cash expenses are processed by `PaymentBankingService` under its serializable transaction and per-expense application lock. The cash route credits the company's active `CASH_ON_HAND` posting account and debits an active expense posting account with the exact category name. If none matches uniquely, it provisions or uses `5290 / GENERAL_EXPENSES`. It uses the saved expense exchange rate when conversion to the company currency is needed. No external payment API or new exchange-rate lookup is made.

The journal has source `Expense` and source document ID equal to the original expense ID. Reprocessing checks the existing journal and cash credit instead of inserting another. Voiding creates one linked journal reversal. Existing cash expenses with bank withdrawals are held for review; the worker does not silently reverse historical bank entries.

The repair command is restricted to the reviewed SparkFinance EXP-3 record: company 2, INR 20,000, Cash, bank link 203. It preserves the original expense and original bank transaction, adds one opposite bank transaction, and creates the cash journal in the same transaction. A matched bank statement or completed bank period blocks automatic correction. Before/after financial snapshots are saved under `tmp/code-review/cash-expense-repair/` without bank account numbers or credentials.

Run from the backend repository root:

```powershell
dotnet build Maintenance/CashExpenseRepair/CashExpenseRepair.csproj -p:UseAppHost=false -p:OutputPath=bin/Review/
# Inspect only by default:
dotnet Maintenance/CashExpenseRepair/bin/Review/CashExpenseRepair.dll
# Apply only after authorizing the reviewed EXP-3 correction:
dotnet Maintenance/CashExpenseRepair/bin/Review/CashExpenseRepair.dll --apply-exp-3
```

The repair is idempotent. Restart BankingService with the updated code before applying it. The corrected bank link retains state `Reversed`, while `AccountingState` remains `Posted` for the cash journal. Later cash-expense voids are polled separately. The cash-route CHECK constraint protects writes from older workers sharing the same database. Do not start a second BankingService on the same ports.

Run isolated tests:

```powershell
dotnet build BankingService.Tests/BankingService.Tests.csproj -p:UseAppHost=false -p:OutputPath=bin/Review/
dotnet BankingService.Tests/bin/Review/BankingService.Tests.dll --cash-expense-checks
```

Tests create and remove a unique LocalDB test database; they never create test expenses in SparkFinance.

Install the reviewed cash-routing protection (also supplied as Banking migration `20261217183000_ProtectCashExpensesFromBankWithdrawals`):

```powershell
dotnet Maintenance/CashExpenseRepair/bin/Review/CashExpenseRepair.dll --install-cash-protection
dotnet Maintenance/CashExpenseRepair/bin/Review/CashExpenseRepair.dll --verify-exp-3
```

The database guard uses a scalar function and CHECK constraint rather than a table trigger, preserving compatibility with older EF OUTPUT statements. It rejects new cash expense bank links and prevents resetting a corrected link to bank-posted status. Existing legacy links remain in place for explicit review; the constraint is installed without validating historical rows. Other payment sources and non-cash expenses retain their existing routes.
