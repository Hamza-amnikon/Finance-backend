# Finance code review — 15 December 2026

This is an initial review of the current working trees, including existing uncommitted changes. It covers project setup, builds, frontend checks, selected backend checks, and authentication/company-access code paths. It is not an exhaustive audit of every file or a browser acceptance test. Existing local changes were preserved.

## Findings

### P1 — SQL Server reads bypass session and company verification in the shared read-scope helper

`Shared/Http/FinanceCompanyAccess.cs:17–19` returns a successful, unrestricted scope whenever `Database:Provider` is not `MySql`, including the default SQL Server configuration. `SalesInvoiceService.API/Controllers/CustomerStatementsController.cs:23,44` and `SalesInvoiceService.API/Controllers/SalesPaymentsController.cs:38` rely on this helper for their access checks. These controllers have no separate authorization attribute, and SalesInvoiceService does not install a global authenticated-user requirement.

As a result, requests reaching these API endpoints in a SQL Server deployment can read customer statements or received-payment lists without the Finance session/company checks used by other controllers. This conclusion comes from source review; deployed reverse-proxy or network restrictions were not inspected. Apply session and company verification independently of the database provider, and verify anonymous requests, users from another company, and authorized users against both providers.

### P2 — The permission-page registration script no longer understands the sidebar

`finance-frontend/scripts/registerPermissionPages.mjs:7` parses section-title JSX and `childItem(...)` calls from Sidebar.jsx. The current sidebar renders module links instead. Running `npm test` reproduces the failure in `scripts/registerPermissionPages.test.mjs:10`: "Navigation pages could not be read uniquely. Review Sidebar.jsx before registering." This prevents the registration script from deriving the current page catalog. Read the maintained page/module catalog instead of parsing the old JSX structure.

### P2 — The permission-policy test project does not compile

`PermissionPolicy.Tests/PermissionPolicy.Tests.csproj:10` includes every file under `PermissionService.API/Authentication/*.cs`. This now includes `RolePermissionsAccessFilter.cs`, which requires EF Core, PermissionDbContext, model types and RolePermissionRequest that this test project does not reference. Running the project reports CS0234 and CS0246, so its policy checks never execute. Restrict the linked files to the intended authentication components or add the required project references without duplicating types.

## Verification

- Backend solution build passed with zero warnings and zero errors using `dotnet build SparkFinanceBackend.slnx --no-restore --nologo -v quiet -p:UseAppHost=false -p:OutputPath=bin/Review/`.
- Frontend production build passed before and after the requested styling update. Build output was written under this review directory. Vite reports an existing large-bundle warning.
- Frontend lint completed successfully with existing warnings.
- Frontend tests: 161 passed; one failed (the permission registration issue above). This was reproduced before the styling change.
- Passed backend projects: SharedJwtValidation.Tests, EntraAuthentication.Tests, RoleActionAccess.Tests, FinancialLockCompatibility.Tests, ClientLocationCancellation.Tests, UserService.Tests.
- EntraAuthentication.Tests required `-p:StaticWebAssetsEnabled=false` to avoid a static-web-assets endpoint error with the installed .NET 11 SDK and the review output path. Authentication checks then passed; assembly-version warnings were emitted.
- PermissionPolicy.Tests failed to compile as described above.
- ReferenceValidation.Tests could not run with `--no-restore` because its NuGet assets file is absent.
- Database integration suites were not run. No application database migration, reset or data update was performed.

## Requested visual change

The correct Finance frontend checkout is `C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend`, with remote `https://github.com/Hamza-amnikon/Finance-Frontend.git`.

Document-number columns in listing tables now use the existing invoice/estimate blue (`#2563eb`). Shared Records columns opt in through `isDocumentNumber`; vendor credits use the same shared CSS class. The scope includes purchase orders, bills, received/made payments, related invoice/bill columns, vendor credits, journals, expenses, claims, bank transfers, internal requests and document report lists. Existing blue invoice, estimate and credit-note lists retain their styling. The new CSS applies only on screen; issued documents and print layouts were not edited.
