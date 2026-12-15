# Existing document numbering

This SQL Server maintenance utility applies `TYPE-BRANCH-YEAR-SEQUENCE` to previously numbered documents. It reads the invoice service's configured development connection. Run it from the backend root while the backend services are stopped.

```powershell
dotnet run --project Maintenance/DocumentRenumbering --configuration Release -- prepare .artifacts/existing-document-renumbering
dotnet run --project Maintenance/DocumentRenumbering --configuration Release -- verify .artifacts/existing-document-renumbering
dotnet run --project Maintenance/DocumentRenumbering --configuration Release -- apply .artifacts/existing-document-renumbering
```

`prepare` saves the original rows, a CSV mapping, and a checked update plan without changing data. `verify` runs the complete plan in a transaction, checks every changed value and all remaining values, then rolls back. `apply` repeats those checks and commits. If the records have changed since preparation, the utility refuses to apply the old plan. Choose a fresh backup directory to prepare another plan.

Banking worker retry scheduling timestamps are excluded from the stale-plan comparison; these operational timestamps are captured again and preserved during each transaction. All business fields remain checked.

Documents already using the new format retain their numbers. Older numbers receive the next available sequence within their document type, branch code, and document year, ordered by document date and record ID. Drafts without final numbers remain drafts. Counters advance past all assigned numbers.

The current prefixes are `EST`, `INV`, `CDN`, `PAY`, `PUR`, `BILL`, `VCN`, and `PMT`. To update only the former `CN`, `PO`, `VC`, and `PM` prefixes while preserving the entire branch/year/sequence suffix, add `--prefixes-only` to each prepare, verify, and apply command. Use a fresh backup folder. Existing counter high-water marks carry forward to the new prefix scopes; old scope rows remain reserved so older sequences are not accidentally reused.

Converted estimate and purchase order references, vendor payment bill references, vendor credit applications, banking links, bank descriptions, and ledger source references are updated together. IDs, dates, statuses, amounts, financial balances, imported bank statement data, vendor-issued invoice/credit references, and historical audit records are preserved. SQL row versions advance for updated records, so refresh open edit forms afterward.

Keep the backup directory local; it contains saved financial document data. `before-backup.json`, `old-to-new-numbers.csv`, `renumbering-plan.json`, `after-verified.json`, and `committed.txt` identify the exact completed run.
