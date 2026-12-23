const fs = require("node:fs");
const path = require("node:path");
const root = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend";
function update(relative, replacements)
{
    const file = path.join(root, relative);
    let source = fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");
    for (const [before, after] of replacements)
    {
        if (!source.includes(before))
        {
            throw new Error("Expected source missing: " + relative + " / " + before);
        }
        source = source.replace(before, after);
    }
    fs.writeFileSync(file, source);
}
update("src/Admin/moduleRoutes.jsx", [
    ['import Expenses from "./expenses management/expenses/Expenses";', 'import Expenses from "./expenses management/expenses/Expenses";\nimport PettyCashTracker from "./expenses management/expenses/PettyCashTracker";'],
    ['    [\n        "Expense Claims",', '    [\n        "Cash On Hand",\n        "/expenses/cash-on-hand",\n        PettyCashTracker\n    ],\n    [\n        "Expense Claims",']
]);
update("src/live/financeModuleOverviews.js", [
    ['path: "/expenses?view=petty-cash"', 'path: "/expenses/cash-on-hand"']
]);
update("src/Admin/expenses management/expenses/Expenses.jsx", [
    ['import { useSearchParams } from "react-router-dom";\nimport PettyCashTracker from "./PettyCashTracker";', 'import {\n    Navigate,\n    useSearchParams\n} from "react-router-dom";'],
    ['    return params.get("view") === "petty-cash" ? <PettyCashTracker /> : <Expenses />;', '    if (params.get("view") === "petty-cash")\n    {\n        return <Navigate to="/expenses/cash-on-hand" replace />;\n    }\n\n    return <Expenses />;']
]);
update("src/Admin/expenses management/expenses/PettyCashTracker.jsx", [
    ['title="Cash On Hand"', 'title="Cash On Hand Dashboard"'],
    ['subtitle="Track petty cash added, spent and carried forward."', 'subtitle="Your cash balance, additions and spending in one place."'],
    ['                <Typography sx={{ mb: 1 }}>Carried forward: <strong>{money(report.data.opening, currency)}</strong></Typography>', `                <Card
                    variant="outlined"
                    sx={{ mb: 3, borderColor: "primary.light", backgroundColor: "primary.main", color: "primary.contrastText" }}
                >
                    <CardContent sx={{ p: { xs: 3, md: 4 } }}>
                        <Typography variant="h6">Cash On Hand balance</Typography>
                        <Typography
                            component="p"
                            variant="h3"
                            fontWeight={700}
                            sx={{ my: 1, overflowWrap: "anywhere" }}
                        >
                            {money(report.data.remaining, currency)}
                        </Typography>
                        <Typography>{company?.name} · Selected month closing balance</Typography>
                        <Typography sx={{ mt: 1 }}>
                            Carried forward: {money(report.data.opening, currency)}
                        </Typography>
                    </CardContent>
                </Card>`]
]);
console.log("Cash On Hand has a dedicated dashboard route and prominent balance.");
