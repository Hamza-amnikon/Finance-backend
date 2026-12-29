# Completed Finance business-data reset

Completed at 2026-12-29T13:41:37.1140012Z. The user explicitly authorized clearing all business data while retaining setup.

- Cleared 44 transaction/history/counter tables in one committed transaction (46,29,195 rows at reset).
- Preserved all 30 setup/migration tables. Users (7), roles (6), permission definitions (37) and company grants (443) match the pre-reset snapshot.
- Kept companies, branches, bank account identities/details, Chart of Accounts, tax settings, saved rates, templates/profiles, payment choices, numbering formats and migration metadata.
- Cleared bank opening balances/dates as financial starting data. Document sequence counter rows were cleared; SQL table identity metadata was not reseeded.
- Confirmed all business transaction tables remain empty after restarting the original 16 local services. Sales and expense report scope/response checks passed (70 checks).
- A separate already-running Finance instance automatically refreshed daily FX rates after commit. Core setup remains identical; the refreshed fields are RateToInr and RetrievedAtUtc. Fresh audit/rate-check events now exist; prior history was cleared.
- Preserved foreign-key definitions/trust. A full backup passed SQL Server checksum verification before deletion. A complete trial reset was rolled back and the original baseline rechecked before the final reset committed.

## Recovery evidence

The full database backup is on SQL Server at:

```text
C:\Program Files\Microsoft SQL Server\MSSQL17.SQLEXPRESS\MSSQL\Backup\SparkFinance_before_business_reset_74ef9768def245b493762eeff868975a.bak
```

The local ignored backup folder contains plan.json, settings-before.json, settings-expected.json, verification.json and applied.json:

```text
C:\Users\2020023\MahinoorCode\SPARK-BACKEND\finance-backend\backups\business-reset-20261229-190844-5ecf185f
```

Fresh technical events are expected once services run. No old business transaction was recreated in the final checks.
