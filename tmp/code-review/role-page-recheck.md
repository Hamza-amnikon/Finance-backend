# Role, card and company access recheck

No additional access mismatch was found in the automated checks described here. This is a read-only policy, routing, integration and build review after the backend fixes. It is not a manual visual walkthrough of every page or a real-user sign-in test.

## Current saved access

| Role | Active assigned users | Visible cards | Companies with saved View grants |
| --- | ---: | ---: | --- |
| CA-Dubai | 0 | 37 of 37 | 1 and 2 |
| CA-Turbhe | 0 | 37 of 37 | 1 and 2 |
| CEO | 2 | 37 of 37 | 1 and 2 |
| General Manager | 3 | 37 of 37 | 1 and 2 |
| Manager | 1 | 37 of 37 | 1 and 2 |
| Admin | 1 | 37 of 37 | Verified administrator access |

Both CA roles have no active assigned users, so their saved policy was tested using isolated identities. Broad card/company access in this table comes from the existing grants and was preserved. Existing differences in company/action grants, including Manager restrictions, were compared individually rather than inferred from role names.

## Checks completed

- Fresh read-only database snapshots before and after the checks are identical for all 6 roles, 7 users, 37 permission definitions and 443 company grants.
- 41,853 frontend comparisons passed: all 37 card destinations are registered; canonical permission pages exist and are active; saved-role card visibility and direct routes agree; company/action checks match independently read grants. Isolated single-page policies verify denied cards, denied direct URLs, denied companies, view-only Create denial and anonymous denial. Cash On Hand correctly inherits Expenses. These checks exercise access helpers and route registration, not rendered browser controls.
- 3,589 backend comparisons passed using the actual GeneralLedgerAccess permission queries and CompanyAccessController against the existing database in read-only mode. All 37 catalog page policies were checked for every role, including action company sets, branch choices and an ungranted company. Token/session verification was substituted only inside this diagnostic; no live user session or token was created or impersonated.
- 70 report checks passed using real report controllers and read-only data queries with isolated role scopes derived from the fresh saved grants. Sales and expense reports preserve exactly the expected authorized rows and original amounts for each role. Separate single-company and denied-page cases also passed.
- The focused access suites still pass: 112 remaining-gap checks and 312 backend read checks. They use disposable LocalDB fixtures/inert services for mutation paths. Further tests passed for saved Create/Post actions (15), Chart of Accounts (22), General Ledger access, verified SSO/Admin identity, revoked sessions, inactive identities, cookie/JWT/OIDC behavior and forwarded credentials.
- All 186 frontend tests passed and the full frontend production build succeeded, covering compilation of the registered page components.
- All 23 protected live GET checks returned HTTP 401 without credentials, including reports, directories, receipt summary, tax choices, maintenance, company lookups, transfer detail and Cash On Hand. Response bodies were discarded. No live mutation requests were sent.
- Reviewed the navigation guards, Sidebar, header search, branch/action helpers and cross-page lookup dependencies. Branch Comparison uses its own registered route. Role choices remain readable through existing Roles, Users or Role Permissions View grants. Organization uses company/branch settings; the Admin-only legacy unowned-profile endpoint is not its current page implementation.

## Preserved data and limits

No application permission policy, saved grant, role assignment or financial record was changed during this recheck. Only diagnostic source and verification artifacts were added/updated. No background workers were registered by the diagnostics, and the running APIs were not restarted for these tests.

No browser automation or real-user sign-ins were used. Visual layout, every form interaction and live write workflows were not exercised. The tests do not constitute an exhaustive authorization proof for every payload or deployment. SQL Server was exercised; provider-flag tests do not substitute for a real MySQL deployment test.

## Evidence

- `role-card-recheck.json`
- `role-company-recheck.json`
- `read-only-report-scope-checks.json`
- `role-recheck-live-reads.json`
- `page-access-before-role-recheck.json` and `page-access-snapshot.json`
- `role-recheck-access-output.txt`, `role-recheck-read-output.txt`, `role-recheck-actions-output.txt`, `role-recheck-coa-output.txt`, `role-recheck-ledger-output.txt`, `role-recheck-auth-output.txt`
