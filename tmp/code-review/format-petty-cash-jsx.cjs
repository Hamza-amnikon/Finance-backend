const fs = require("node:fs");
const { createRequire } = require("node:module");
const root = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend";
const requireFrontend = createRequire(root + "/package.json");
const { parse } = requireFrontend("@babel/parser");
const file = root + "/src/Admin/expenses management/expenses/PettyCashTracker.jsx";
const original = fs.readFileSync(file, "utf8");
const ast = parse(original, { sourceType: "module", plugins: ["jsx"] });
const edits = [];
function visit(node, depth = 0)
{
    if (!node || typeof node !== "object")
    {
        return;
    }
    if (node.type === "JSXElement")
    {
        const opening = node.openingElement;
        if (opening.attributes.length > 1)
        {
            let cursor = opening.name.end;
            const indent = " ".repeat(8 + depth * 4);
            for (const attribute of opening.attributes)
            {
                edits.push([cursor, attribute.start, "\n" + indent + "    "]);
                cursor = attribute.end;
            }
            edits.push([cursor, opening.end, "\n" + indent + (opening.selfClosing ? "/>" : ">")]);
        }
    }
    const childDepth = depth + (node.type === "JSXElement" || node.type === "JSXFragment" ? 1 : 0);
    for (const [key, value] of Object.entries(node))
    {
        if (["loc", "start", "end", "extra"].includes(key))
        {
            continue;
        }
        if (Array.isArray(value))
        {
            value.forEach(item => visit(item, childDepth));
        }
        else if (value && typeof value === "object")
        {
            visit(value, childDepth);
        }
    }
}
visit(ast);
let formatted = original;
for (const [start, end, replacement] of edits.sort((left, right) => right[0] - left[0]))
{
    formatted = formatted.slice(0, start) + replacement + formatted.slice(end);
}
const clean = (key, value) => ["loc", "start", "end", "extra"].includes(key) ? undefined : value;
if (JSON.stringify(ast, clean) !== JSON.stringify(parse(formatted, { sourceType: "module", plugins: ["jsx"] }), clean))
{
    throw new Error("Formatting would change the JSX syntax tree.");
}
fs.writeFileSync(file, formatted);
console.log("Expanded JSX properties; syntax tree unchanged.");
