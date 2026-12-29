# Remaining backend endpoint access review

The review found additional access gaps after the previous seven fixes. The authorized fixes are now implemented, rebuilt and running locally. The findings below describe the original behavior; see the implementation and verification section for the final state. No saved role permissions or financial records were edited as part of these fixes or tests.

## Coverage and limits

- Inventoried 286 controller verb/route combinations in 66 controllers across 17 service/source areas. This includes route aliases and the seven previously fixed areas.
- Reviewed authentication and scope checks in the relevant controllers, action filters, called services and repositories. The inventory found 243 routes with some guard evidence and 43 without direct guard evidence. Guard presence alone is not proof of correct company isolation: two failures were reproduced inside guarded controllers.
- Separately reviewed the development-admin login/session/refresh/logout routes and Auth Service health route. Login/health/reference-data routes are not automatically treated as private financial endpoints.
- Sent only read-only GET requests to running services. Tested 15 candidate/control reads and 17 further controls; 10 candidate reads returned HTTP 200 without credentials. All 22 control reads returned 401 after correcting the role-assignment URL.
- Used an ephemeral local test host, inert write-service mocks and a uniquely named disposable LocalDB database for seven anonymous write-entry probes and two company-isolation probes. No POST, PUT or DELETE was sent to a live Finance API.
- Both provider configuration flags were exercised, but fixture database access used SQL Server LocalDB, not a running MySQL server. The source and running-local-service findings do not establish external network exposure or constitute an exhaustive authorization proof for every payload or deployment.

## 1. Critical: accounting posting and reversal entry points

Five POST actions in AccountingService.API/Controllers/AccountingPostingsController.cs have no session, page/company or verified internal-service authorization before calling their posting services:

- `/api/accounting-postings/sales-invoices`
- `/api/accounting-postings/sales-credit-notes`
- `/api/accounting-postings/purchase-bills`
- `/api/accounting-postings/payments-received`
- `/api/accounting-postings/payments-made`

All five returned 200 and reached inert posting-service mocks from anonymous HTTP requests in isolated tests. The real services validate business fields and save journals, but have no caller authorization boundary; validating CompanyId and account ownership does not establish the caller's permission to use that company.

PaymentMadeReversalsController.cs:19 and PurchaseBillReversalsController.cs:19 likewise call reversal services without caller authorization. These were source reviewed, not exercised against live financial records.

These routes are also used by internal workers. A fix must preserve legitimate worker processing through verified service-to-service authorization rather than simply requiring a browser cookie everywhere.

## 2. High: invoice payment and conversion paths

SalesInvoicePaymentsController.cs:22 calls payment creation without checking the user's page/action/company grants. An isolated anonymous POST reached the inert payment-service mock with HTTP 200. Its GET summary at line 65 also has no record-company check; the live summary for an existing invoice returned 200 without credentials.

ReceivedPaymentVoidsController.cs:19 calls the concrete void service without a caller or company check; that service directly loads and updates payment records. This was source reviewed only.

SalesInvoiceConversionsController.cs:19 calls conversion without a local page/company/action check. An isolated anonymous POST reached the conversion mock with 200. Real conversion calls other protected services, so this does not prove every anonymous real conversion can finish; its local replay/existing-invoice path still needs an explicit access check.

## 3. High: reports expose financial data anonymously

- SalesReportsController.cs:19: live `GET /api/sales-reports` returned 200 and financial JSON without credentials. Queries are not restricted to the caller's permitted branches/companies.
- ExpenseReportsController.cs:25: live `GET /api/expense-reports` returned 200 and financial JSON without credentials. The cross-module report has no caller company scope before querying bills, expenses, credits and claim/payment data.

## 4. High: organization profiles have unguarded reads and writes

OrganizationProfilesController.cs provides list/detail/create/update/delete with no caller/page/company guard. Save and delete call SaveChangesAsync directly. The live anonymous list returned 200; its current list was empty. Mutating operations were reviewed in source, never run against the live database. Any fix needs an explicit ownership/mapping rule for these profiles.

## 5. High: payment-sync maintenance routes

PaymentBankingController.cs exposes an unscoped status read and a `received/{paymentId}/resolve` POST without caller authorization or a permitted-company filter. Resolution can change bank/accounting state through PaymentBankingService.

The status GET was deliberately not called on the live API: GetSettingsAsync can insert a missing settings seed row. These routes were source reviewed only. A fix must distinguish authorized operator actions from background service processing.

## 6. High: two company-isolation failures on SQL Server

**Expense bank lookup:** In an isolated HTTP fixture with a verified scope containing only company 1, `GET /api/expenses/bank-accounts?companyId=2` returned 200 and company 2's account details. ExpensesController.cs:GetCompanyLookupScopeAsync returns an unrestricted scope for non-MySQL EF providers. ExpenseAccessFilter checks page access, but its result filtering recognizes typed BankAccount model lists; this action returns anonymous projections, which escape that filter. An unauthenticated live request correctly gets 401, so this is an authenticated company-isolation failure.

**Transfer detail:** In an isolated fixture with only company 1 allowed, `GET /api/bank-transfers/1` returned a transfer with destination company 2 and its destination account name. BankTransfersController.cs:GetById uses source-company OR destination-company access. The list service requires BOTH companies. FinanceBranchReadFilter adds the stricter detail check only when its MySQL configuration flag is set; SQL Server skips it. The MySQL-flag fixture returned 404 for the same mocked transfer; no real MySQL database was tested.

## 7. Medium: company tax choices and directories

Anonymous live reads returned 200 for all three company tax-choice endpoints:

- `/api/sales-invoices/tax-settings`
- `/api/sales-estimates/tax-settings`
- `/api/bills/tax-settings`

The selected branch is mapped to a company, but not checked against the caller's allowed document page/company grants. Purchase-order tax choices, by comparison, correctly returned 401.

The branch directory and role/active-role directories also returned 200 without authentication. Role status/detail routes have the same missing guard in source. Global reference data such as countries, currencies, payment-mode names and exchange rates are listed in the inventory separately: sharing these may be intentional, but the desired authentication policy should be explicit.

## 8. Permission-route mismatch affecting allowed users

The registered Branch Comparison page is `/reports/branches`. CompanySetupService.js and ExpenseAccessFilter.cs still use `/reports/branch-comparison` for its company-lookup usage. This can make a user with only Branch Comparison access fall back to an Organization-protected lookup or an unknown permission route. This is a source-confirmed access/functionality mismatch, not a new financial-data leak.

## Evidence files

- `backend-endpoint-inventory.json`: routes, source lines and guard review leads.
- `remaining-endpoint-live-reads.json`: anonymous read results; response data was discarded after byte counting.
- `remaining-endpoint-live-controls.json`: protected control endpoints and statuses.
- `remaining-access-fix-tests.json`: final isolated regression summary. The earlier disposable repro output was replaced during test conversion and is not retained as evidence; its observed behavior is described above.
- `remaining-access-live-verification.json`: post-restart anonymous GET verification, with response bodies discarded.
- `read-only-report-scope-checks.json`: real report read comparisons using read-only database access.

## Recommended fix order

1. Protect financial posting/reversal and payment/void entry points, including verified internal-service processing and the relevant company/action grants.
2. Protect company-private report, profile and payment-sync reads/writes.
3. Fix the two SQL Server company-isolation failures and apply consistent provider-independent scoping.
4. Scope document tax choices and branch directories, authenticate role metadata appropriately, and correct the Branch Comparison permission route.

## Implementation and verification

- Added provider-independent page and company guards for reports, tax choices, invoice payments/conversion/void, branch choices, expense account choices and transfer details. Transfer details require both companies. Sales report invoices, credits, payments and credit applications are scoped; expense report document branches and expense/claim company IDs are scoped using parameterized predicates.
- Role reads require authentication and an existing active View grant for Roles, Users or Role Permissions. Writes still require the corresponding Roles action. Permission Service forwards the authenticated session to its configured Role Service, with automatic redirects disabled.
- Legacy organization profiles have no reliable company owner, so this legacy endpoint is restricted to verified Admin access. Existing branch/company document settings retain their normal company guards. No ownership was invented or migrated.
- Payment-sync maintenance reads are scoped and no longer initialize settings on GET. Resolution requires the Banking and Payments pages, correct receipt company and saved Edit/Post actions before entering the service.
- Internal accounting posting/reversal routes require a verified server-configured worker credential, exact operation and mapped company. Reversals additionally check the original journal company. Outgoing credentials are attached only at the configured accounting origin, never accepted from browser headers, and redirects are disabled. Local User Secrets were provisioned and pairings verified; production credentials must be provisioned separately as documented in `Shared/Http/InternalServiceAuthentication.md`.
- Corrected Branch Comparison lookup routing to `/reports/branches` in backend and the user's Finance frontend checkout.
- 112 focused access checks passed using disposable LocalDB fixtures and inert write services, including valid/invalid worker identities, operation/company restrictions, saved Create/Void actions, role directory access, Admin role protection, forwarding and reversal ownership. Both provider flags are tested, but no real MySQL server was exercised.
- Existing 312 backend access checks, 8 aging checks, 25 reconciliation checks and 16 customer statement checks passed. Read-only live-data report comparisons passed 28 checks, preserving allowed rows and amounts. Frontend tests passed 186 checks and its production build passed.
- The complete backend solution rebuilt with zero errors. Existing Visual Studio services were stopped and restarted using the same startup configuration; no duplicate API instances were launched. All 22 final anonymous live GET probes returned 401, including the previously fixed seven areas. No live mutation requests were used for verification.
- A fresh read-only comparison confirmed all 6 roles, 7 users, 37 page definitions and 443 company grants are unchanged. These tests do not claim to prove authorization for every possible payload or deployment.
