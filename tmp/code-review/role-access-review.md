# Role and page access review

This file retains the original findings and first fix verification. For the latest post-fix role/card/company results, see [role-page-recheck.md](role-page-recheck.md). Original exposure findings below are historical, not the current running behavior.

## Fix implementation

The seven financial-data gaps identified below have been fixed in source. Provider-specific read bypasses were removed; company report reads now use a provider-independent page/company filter. Aging now checks its own page permission and restricts both invoice and bill queries to uniquely mapped branches of the permitted companies, using bound parameters. Empty grants, wrong pages, wrong companies and unavailable permission verification do not grant access. Existing role grants, schemas and financial records were not changed.

Validation: all three affected API projects build; 312 new HTTP/access checks passed under both SQL Server and MySQL configuration flags; the fixtures use SQL Server LocalDB, not a MySQL server. Eight existing aging, 25 reconciliation and 16 customer-statement calculation checks passed. Fifteen existing action-permission checks and General Ledger authorization checks also passed. Report test hosts now use an isolated test-only verified identity rather than relying on anonymous production reads.

Activation and live verification: the three affected projects and the full solution rebuilt successfully. The existing Visual Studio startup configuration was restarted with the new builds. All seven previously exposed financial-data endpoints now return HTTP 401 without cookies or bearer credentials, with Cache-Control: no-store. The results are saved in read-access-live-verification.json. Wrong-page and wrong-company denials and authorized responses were checked in isolated HTTP fixtures; live grants were not edited to manufacture restricted test users. The anonymous HTTP results in the original findings table below describe the original build.

## Result

Card visibility matches the saved role permissions. Backend access is not consistently enforced: seven tested financial read endpoints returned JSON to requests with no cookies or Authorization header on the running local SQL Server deployment.

No live users, roles, grants, sessions or financial records were changed. The database snapshot contains no user names, emails or credentials. Tests that create fixtures use disposable databases or in-memory substitutes.

## Saved roles and users

| Role | Active assigned users | Visible cards | Companies with saved View grants |
| --- | ---: | ---: | --- |
| CA-Dubai | 0 | 37 | 1 and 2 |
| CA-Turbhe | 0 | 37 | 1 and 2 |
| CEO | 2 | 37 | 1 and 2 |
| General Manager | 3 | 37 | 1 and 2 |
| Manager | 1 | 37 | 1 and 2 |
| Admin | 1 | 37 | Admin access; explicit grants also exist for 1 and 2 |

All seven saved users are active and have an existing active role. The two CA roles currently have no assigned active users. Broad access is present in the saved grants; the review does not establish that these grants reflect the intended business policy. Manager retains some company/action restrictions, which were respected by the frontend calculation checks.

## Frontend checks

- All 37 card destinations were compared with the actual Role Service permission repository output and independently read permission/assignment rows.
- 7,770 saved-role visibility, direct-route and company/action comparisons passed.
- 33,485 additional simulated checks passed for the five non-admin role names: granting only one canonical page, denying other pages, inherited detail routes, view-only actions, other-company actions and anonymous access.
- The card filter uses permissionPath where configured; Cash On Hand inherits Expenses. Direct URL rendering is guarded separately by DashboardLayout. Sidebar module links and header search also filter by permission checks.
- This was a code and API review, without browser automation or signing into the seven users' live sessions. The simulation tests page-access helpers, rather than every page's rendered action control.

## Confirmed backend findings

These requests were sent without authentication cookies or bearer credentials. Response bodies were discarded after counting bytes; financial details were not printed.

| API read | Anonymous status | Result |
| --- | ---: | --- |
| Vendor list | 200 | Data returned |
| Customer payment list | 200 | Data returned |
| Customer statement client lookup | 200 | Data returned |
| Financial report for company 2 | 200 | Data returned |
| Trial balance for company 2 | 200 | Data returned |
| Aging report | 200 | Data returned |
| Reconciliation report for company 2 | 200 | Data returned |
| Invoice list, control | 401 | Correctly rejected |
| Client list, control | 401 | Correctly rejected |
| Journal list, control | 401 | Correctly rejected |

The vendor controller explicitly returns an unrestricted read scope when Database:Provider is not MySql. Shared FinanceCompanyAccess.GetMySqlReadScopeAsync does the same for customer payment and statement reads. MySqlCompanyReadFilter skips checks for non-MySQL providers on financial report and trial balance actions. The reviewed aging and reconciliation report actions have no corresponding page/company authorization before querying their data.

The exchange-rate status endpoint also returned 200 without authentication; this is shared reference/status data and is listed separately from the seven financial-data findings.

These findings establish that card hiding and direct UI route guards do not fully protect the current API. They are not a claim that every endpoint, action and deployment provider has been tested.

## Backend verification

- RoleActionAccess.Tests: 15 checks passed, including denied create, other-company requests, separate posting permission, forged operator headers and unavailable access-service rejection.
- ChartOfAccountsAccess.Tests: 22 integration checks passed, including denied company reads/writes, view-only restrictions, verified administration and cookie CSRF checks.
- GeneralLedgerAccess.Tests: authorization checks passed for anonymous, denied/missing/duplicate company selections, verified SSO identity, revoked sessions and unavailable verification.
- EntraAuthentication.Tests: passed, including current database role selection, ignored caller-supplied role IDs, inactive user/role rejection and role revocation.
- PermissionPolicy.Tests did not build: its linked-source test project lacks dependencies required by the current permission filter. Not counted as a passing policy test.
- RolePermissionCompany.Tests failed with HTTP 500 where its older fixture expected 400. Its fixture does not register the current controller access filter. Not counted as successful company-policy verification.

## Required follow-up

The endpoint fixes and negative HTTP tests are implemented and the new builds are running. Review the intended role/company/action grants with the owner before changing the broad saved grants; they were deliberately preserved. No financial data repair, schema migration or role-permission update was performed as part of this fix.
