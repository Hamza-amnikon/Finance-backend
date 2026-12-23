const fs = require("node:fs");
const file = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend/src/Admin/expenses management/expenses/PettyCashTracker.jsx";
let source = fs.readFileSync(file, "utf8");
const before = 'sx={{ mb: 3, borderColor: "primary.light", backgroundColor: "primary.main", color: "primary.contrastText" }}';
const after = `sx={{
                        mb: 3,
                        color: "text.primary",
                        "& .MuiTypography-root": { color: "text.primary" }
                    }}`;
if (!source.includes(before))
{
    throw new Error("Expected balance panel style missing.");
}
source = source.replace(before, after);
source = source.replace('                            sx={{ my: 1, overflowWrap: "anywhere" }}', '                            data-testid="petty-cash-balance"\n                            sx={{ my: 1, overflowWrap: "anywhere" }}');
fs.writeFileSync(file, source);
