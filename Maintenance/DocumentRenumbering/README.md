# Quotation numbering upgrade

The sales quotation UI and documents use `Quotation` and new numbers use `QTN`.
Existing API routes, database column names and record IDs remain compatible.

Use the existing maintenance command to upgrade stored `EST` numbers and linked
invoice references. Run it with the services stopped and use a new backup folder:

```powershell
dotnet run --project Maintenance/DocumentRenumbering -- prepare <backup-folder> --prefixes-only
dotnet run --project Maintenance/DocumentRenumbering -- verify <backup-folder> --prefixes-only
dotnet run --project Maintenance/DocumentRenumbering -- apply <backup-folder> --prefixes-only
```

The command reads the invoice service's configured development connection through
user secrets. Preparation saves the original records and an old-to-new number map.
Verification performs the changes in a transaction and rolls back. Application
requires the same baseline and verifies references, sequence counters, record
counts and financial values before committing. Duplicate destination numbers stop
the upgrade. The `QTN` counter retains the highest existing `EST` or `QTN` sequence.

`--prefixes-only` retains every branch code, year and six-digit sequence. It also
supports the existing credit note, purchase order and payment prefix upgrades, so
review the prepared map before applying it. Re-running an upgrade does not
renumber documents that already use the current prefixes.

Run the isolated plan checks without opening the live database:

```powershell
dotnet run --project InvoiceNumbering.Tests -- --quotation-checks
```
