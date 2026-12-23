# Missing posting repair — 18 Dec 2026

Scope: Turbhe company 2; original issue list of four uncleared customer cheques, bill 4, vendor credit 1, and bank-paid expense 2.

The user selected General Expenses (5290) for the bill and vendor credit. The approved repair creates only these journals, using original source dates and amounts:

- `PB-REPAIR-4`: General Expenses debit 3,000; Input CGST debit 270; Input SGST debit 270; Accounts Payable credit 3,540.
- `VC-REPAIR-1`: Accounts Payable debit 1,000; General Expenses credit 1,000.
- `EXP-BANK-2`: General Expenses debit 500; existing mapped bank ledger credit 500. Existing bank transaction 190 is reused; no new withdrawal is created.

Bill item 4's account is corrected from Inventory (1140) to General Expenses (5290), with an audit entry and bill modified timestamp. No source amounts, payment dates, or cheque-clearance statuses are changed.

The four cheques (payment IDs 3, 8, 9, 10) retain their Draft bank entries and have no posted payment journals. Reconciliation now labels confirmed draft cheques Pending rather than missing-posting Issues. Pending classification never hides duplicate source journals.

The repair defaults to inspection. `--apply` uses a serializable transaction, application locks, source guards, existing-journal line validation, and the unique source index. All three journals and the account correction commit together. Repeating it reuses matching journals. Before/after snapshots and verification results are in `tmp/code-review/seven-record-repair/`.

```powershell
dotnet build Maintenance/MissingPostingRepair/MissingPostingRepair.csproj -p:UseAppHost=false -p:OutputPath=bin/SevenRecordReview/
dotnet Maintenance/MissingPostingRepair/bin/SevenRecordReview/MissingPostingRepair.dll --self-test
dotnet Maintenance/MissingPostingRepair/bin/SevenRecordReview/MissingPostingRepair.dll
# Only for the specifically authorized records above:
dotnet Maintenance/MissingPostingRepair/bin/SevenRecordReview/MissingPostingRepair.dll --apply
dotnet Maintenance/MissingPostingRepair/bin/SevenRecordReview/MissingPostingRepair.dll --verify
```

The self-test creates and removes a unique LocalDB database. It never writes fixtures to SparkFinance. The live repair does not clear cheques, create payments, apply vendor credits to bills, or transfer money. It repairs the historical journal gaps only; it does not establish a default ledger mapping for future vendor credits.

Restart AccountingService.API through Visual Studio to load the VendorCredit journal source and Pending reconciliation status. Do not launch a second background instance on its ports.
