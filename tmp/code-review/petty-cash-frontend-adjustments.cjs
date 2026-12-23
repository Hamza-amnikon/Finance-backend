const fs = require("node:fs");
const path = require("node:path");
const root = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend";
const service = path.join(root, "src/Admin/expenses management/expenses/PettyCashService.js");
let text = fs.readFileSync(service, "utf8");
text = text.replace('const root = "/api/expenses/petty-cash";', 'const root = (import.meta.env.VITE_EXPENSE_API_URL || "/api/expenses").replace(/\\/$/, "") + "/petty-cash";');
fs.writeFileSync(service, text);

// Expand the new imports without changing application behavior.
const tracker = path.join(root, "src/Admin/expenses management/expenses/PettyCashTracker.jsx");
text = fs.readFileSync(tracker, "utf8");
text = text.replace(/^import \{ ([^\r\n]+) \} from (.+);$/gm, (match, names, module) => {
    const imports = names.split(", ");
    return imports.length < 2 ? match : "import {\n" + imports.map(name => "    " + name).join(",\n") + "\n} from " + module + ";";
});
text = text.replace('useState({ date: today(), paidTo: "", category: "", purpose: "", amount: "", reference: "", notes: "" })', 'useState({\n        date: today(),\n        paidTo: "",\n        category: "",\n        purpose: "",\n        amount: "",\n        reference: "",\n        notes: ""\n    })');
fs.writeFileSync(tracker, text);
