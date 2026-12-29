# Authorized business data reset

Use this maintenance tool only with explicit authorization to clear the Finance business database. It is not an API or an application startup task. It reads the existing Accounting Service configuration and refuses a database other than `SparkFinance` or an unknown table layout.

The reviewed scope clears 44 explicit tables: business documents and their items, clients/vendors, payments, credits/applications, expenses/claims, petty cash, journals/lines, bank transactions/imports/reconciliations, synchronization links, audit history, exchange-rate check history and document counters. It preserves 30 setup/migration tables, including roles/grants/users, companies/branches, bank account identities/details, Chart of Accounts, tax configuration, saved daily exchange rates, document profiles, payment choices and numbering formats. Bank opening balances/dates are financial starting data and become zero/unconfigured.

Stop the local Finance services before running. External Finance instances may also use the database. Atomic `run` mode acquires table maintenance locks before capturing its baseline; it retains those locks through backup, verification, rolled-back reset validation and commit. A second connection creates a uniquely named SQL Server full `COPY_ONLY` backup with checksums in the server's configured backup directory, and runs `RESTORE VERIFYONLY WITH CHECKSUM`. No delete occurs before this succeeds. Schema and foreign keys remain enabled and unchanged. Unknown tables, foreign-key cycles, active triggers or temporal tables stop the tool.

Run the lock/backup/savepoint test against a disposable LocalDB fixture:

```powershell
dotnet run --project Maintenance/BusinessDataReset --configuration RemainingAccessFix -p:UseAppHost=false -- --self-test
```

After reviewing the explicit table lists, use a **new** workspace-local ignored backup folder:

```powershell
dotnet run --project Maintenance/BusinessDataReset --configuration RemainingAccessFix -p:UseAppHost=false -- run backups/business-reset-<unique-name>
```

The folder contains the exact row-count plan, original and expected setup snapshots/hashes, rollback verification and commit receipt. Snapshots can contain confidential setup values and must remain in the ignored backup folder. The full `.bak` file is on SQL Server, not the developer computer. Keep it until the reset is accepted. Do not overwrite or delete backups as part of the reset.

Standalone `prepare`, `verify`, `apply` modes are also available for a completely quiescent database. They refuse changed row counts or setup between stages; prefer atomic `run` if a remote worker remains active. After commit, verify empty transaction tables and unchanged setup, restart the existing service configuration, and check again for transactions recreated by another instance. Fresh technical audit/rate-check events can appear once services resume.
