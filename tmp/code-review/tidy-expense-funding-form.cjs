const fs = require("node:fs");
const file = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend/src/Admin/expenses management/expenses/ExpenseForm.jsx";
let source = fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");
function replace(before, after)
{
    if (!source.includes(before))
    {
        throw new Error("Expected expense form source missing: " + before);
    }
    source = source.replace(before, after);
}
source = source.replaceAll("Â·", "·").replaceAll("â€¦", "…");
replace('<Box className="expenses-form">', `<Box
                        className="expenses-form"
                        sx={{
                            display: "grid",
                            gridTemplateColumns: { xs: "minmax(0, 1fr)", sm: "repeat(2, minmax(0, 1fr))" },
                            columnGap: 3,
                            rowGap: 2.5,
                            py: 1.5,
                            alignItems: "start",
                            "& > .MuiFormControl-root": { width: "100%", minWidth: 0 }
                        }}
                    >`);
replace('<Box sx={{ gridColumn: "1 / -1" }}>\n                            <FormControlLabel', `<Box
                            sx={{
                                gridColumn: "1 / -1",
                                border: "1px solid",
                                borderColor: "divider",
                                borderRadius: 2,
                                px: 2,
                                py: 1,
                                backgroundColor: "action.hover"
                            }}
                        >
                            <FormControlLabel`);
replace('label="Add this amount to the Cash On Hand tracker"', 'label="Add to Cash On Hand"\n                                sx={{ m: 0, alignItems: "center" }}');
replace('<Typography variant="body2" color="text.secondary">\n                                    Cash is added when this expense is recorded. Spending recorded in the tracker will not charge your accounts again.', `<Typography
                                    variant="body2"
                                    color="text.secondary"
                                    sx={{ pl: 5.25, pb: 1, lineHeight: 1.6 }}
                                >
                                    Cash is added once when recorded. Spending only reduces the tracker balance.`);
replace('                                    {row.name} · {row.currency}\n                                    {row.lastFour ? " · " + row.lastFour : ""}', '                                    {row.name} · {row.currency}\n                                    {row.lastFour ? " · ending " + row.lastFour : ""}');
replace('                        <Box>\n                            <Button\n                                component="label"', `                        <Box sx={{ display: "flex", flexDirection: "column", alignItems: "flex-start", gap: 1 }}>
                            <Button
                                component="label"`);
replace('                                display="block"\n                                sx={{\n                                    mt: 1\n                                }}', '                                component="p"\n                                color="text.secondary"\n                                sx={{ m: 0, display: "block", overflowWrap: "anywhere", lineHeight: 1.6 }}');
replace('                        px: 3,\n                        pt: 2', '                        px: 3,\n                        py: 2,\n                        lineHeight: 1.6');
fs.writeFileSync(file, source);
console.log("Expense form layout, funding section, receipt spacing and text encoding updated.");
