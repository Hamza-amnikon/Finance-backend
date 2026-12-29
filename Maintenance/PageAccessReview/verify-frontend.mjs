import assert from "node:assert/strict";
import { readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";

const frontend = resolve(process.argv[2] || "../SPARK-FRONTEND/finance-frontend");
const load = path => import(pathToFileURL(join(frontend, path)));
const { financeModuleCatalog } = await load("src/live/financeModuleCatalog.js");
const { canViewPage, canUsePageAction, isValidPagePermissions } = await load("src/auth/pageAccess.js");
const { readNavigationPages } = await load("scripts/registerPermissionPages.mjs");
const snapshot = JSON.parse(await readFile("tmp/code-review/page-access-snapshot.json", "utf8"));
const before = JSON.parse(await readFile("tmp/code-review/page-access-before-role-recheck.json", "utf8"));
for (const field of ["roles", "users", "catalog", "grants"])
{
    assert.deepEqual(snapshot[field], before[field], field + " changed");
}
const cards = Object.values(financeModuleCatalog).flatMap(module => module.cards);
const pages = readNavigationPages();
const actions = ["canView", "canCreate", "canEdit", "canDelete", "canApprove", "canExport", "canCancel", "canIssue", "canPost", "canVoid", "canReverse", "canReconcile"];
const routeSources = await Promise.all(["src/routes/AppRoutes.jsx", "src/Admin/moduleRoutes.jsx"].map(path => readFile(join(frontend, path), "utf8")));
const literalRoutes = new Set(routeSources.flatMap(source => [...source.matchAll(/"(\/[a-zA-Z0-9_/:.-]*)"/g)].map(match => match[1])));
// The internal-payment route is imported from the shared catalog rather than duplicated as a string.
literalRoutes.add(financeModuleCatalog.banking.cards.find(card => card.title === "Internal Payment Requests").path);
let checks = 0;
function check(actual, expected, message)
{
    assert.deepEqual(actual, expected, message);
    checks++;
}
for (const card of cards)
{
    check(literalRoutes.has(card.path), true, card.title + " has a registered route");
    check(pages.some(page => page.route === (card.permissionPath || card.path)), true, card.title + " is registered for permission setup");
    check(snapshot.catalog.some(page => page.route === (card.permissionPath || card.path) && page.status === "Active"), true,
        card.title + " has an active saved permission page");
}
const summaries = [];
for (const role of snapshot.roles)
{
    const user = { role: role.role, authMethod: "microsoft", isAdmin: role.role === "Admin" };
    const permissions = snapshot.permissions[role.roleId];
    check(isValidPagePermissions(permissions), true, role.role + " permission response is valid");
    const activeCatalog = snapshot.catalog.filter(page => page.status === "Active");
    const independent = activeCatalog.flatMap(page => snapshot.grants.filter(grant => grant.roleId === role.roleId &&
        grant.permissionId === page.permissionId && grant.companyId > 0 && grant.canView).map(grant => ({ ...grant, route: page.route })));
    const visible = [];
    for (const card of cards)
    {
        const route = card.permissionPath || card.path;
        const expected = role.role === "Admin" || independent.some(grant => grant.route === route);
        check(canViewPage(user, permissions, route), expected, role.role + " card " + card.title);
        check(canViewPage(user, permissions, card.path), expected, role.role + " direct route " + card.path);
        if (expected)
        {
            visible.push(card.title);
        }
        for (const companyId of [1, 2, 999999])
        {
            for (const action of actions)
            {
                const allowed = role.role === "Admin" || independent.some(grant => grant.route === route && grant.companyId === companyId && grant[action]);
                check(canUsePageAction(user, permissions, route, action, companyId), allowed,
                    `${role.role} ${route} company ${companyId} ${action}`);
            }
        }
    }
    summaries.push({ role: role.role, activeUsers: snapshot.users.filter(user => user.roleId === role.roleId && user.isActive).length,
        visibleCards: visible.length, companies: [...new Set(independent.map(grant => grant.companyId))].sort(), visible });

    if (role.role !== "Admin")
    {
        for (const grantedPage of pages)
        {
            const restricted = pages.map(page => ({ route: page.route, companyId: page.route === grantedPage.route ? 1 : null,
                canView: page.route === grantedPage.route, canCreate: false }));
            for (const card of cards)
            {
                const route = card.permissionPath || card.path;
                const allowed = route === grantedPage.route;
                check(canViewPage(user, restricted, card.path), allowed, "Isolated single-page card/direct route");
                check(canUsePageAction(user, restricted, route, "canView", 1), allowed, "Isolated allowed company");
                check(canUsePageAction(user, restricted, route, "canView", 2), false, "Isolated denied company");
                check(canUsePageAction(user, restricted, route, "canCreate", 1), false, "View does not grant Create");
                check(canViewPage(null, restricted, card.path), false, "Anonymous route blocked");
            }
        }
    }
}
await writeFile("tmp/code-review/role-card-recheck.json", JSON.stringify({ checks, cards: cards.length, canonicalPages: pages.length,
    roles: summaries, liveWrites: false, coverage: "Frontend access helpers, route registration and fresh saved grants; no browser sessions" }, null, 2));
console.log(`${checks} frontend role, card, route, company and action checks passed.`);
for (const role of summaries)
{
    console.log(`${role.role}: ${role.visibleCards}/${cards.length} cards, companies ${role.companies.join(", ")}, ${role.activeUsers} active users`);
}
