const fs = require("node:fs");
const file = "C:/Users/2020023/MahinoorCode/SPARK-FRONTEND/finance-frontend/src/Admin/expenses management/expenses/PettyCashTracker.jsx";
let source = fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");
source = source.replace("    Stack,\n    Typography", "    Stack,\n    Table,\n    TableBody,\n    TableCell,\n    TableContainer,\n    TableHead,\n    TableRow,\n    Typography");
const start = source.indexOf("                {!report.data.entries.length &&");
const end = source.indexOf("            </>}", start);
if (start < 0 || end < 0)
{
    throw new Error("Spending details section missing.");
}
const table = `                <TableContainer
                    component={Card}
                    variant="outlined"
                    sx={{ overflowX: "auto" }}
                >
                    <Table
                        aria-label="Petty cash spending details"
                        sx={{ minWidth: 1080 }}
                    >
                        <TableHead>
                            <TableRow>
                                <TableCell>Date</TableCell>
                                <TableCell>Paid to</TableCell>
                                <TableCell>Category</TableCell>
                                <TableCell>Purpose</TableCell>
                                <TableCell>Notes</TableCell>
                                <TableCell align="right">Amount</TableCell>
                                <TableCell>Reference</TableCell>
                                <TableCell>Status</TableCell>
                                <TableCell>Actions</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {!report.data.entries.length && (
                                <TableRow>
                                    <TableCell
                                        colSpan={9}
                                        align="center"
                                        sx={{ py: 4, color: "text.secondary" }}
                                    >
                                        No spending recorded this month.
                                    </TableCell>
                                </TableRow>
                            )}
                            {report.data.entries.map(row => (
                                <TableRow
                                    key={row.id}
                                    hover
                                    sx={{ opacity: row.status === "Voided" ? 0.65 : 1, "& > td": { verticalAlign: "top" } }}
                                >
                                    <TableCell sx={{ whiteSpace: "nowrap" }}>
                                        {formatDisplayDate(row.date)}
                                    </TableCell>
                                    <TableCell sx={{ minWidth: 120, overflowWrap: "anywhere" }}>{row.paidTo}</TableCell>
                                    <TableCell sx={{ overflowWrap: "anywhere" }}>{row.category}</TableCell>
                                    <TableCell sx={{ minWidth: 160, whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{row.purpose}</TableCell>
                                    <TableCell sx={{ minWidth: 140, whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{row.notes || "—"}</TableCell>
                                    <TableCell
                                        align="right"
                                        sx={{ whiteSpace: "nowrap", fontWeight: 700 }}
                                    >
                                        {money(row.amount, currency)}
                                    </TableCell>
                                    <TableCell sx={{ overflowWrap: "anywhere" }}>{row.reference || "—"}</TableCell>
                                    <TableCell>
                                        <Chip size="small" label={row.status} />
                                        {row.voidReason && (
                                            <Typography
                                                variant="caption"
                                                component="p"
                                                sx={{ mt: 1, minWidth: 120, overflowWrap: "anywhere" }}
                                            >
                                                {row.voidReason}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Stack direction="row" spacing={1}>
                                            {row.receiptName && (
                                                <Button size="small" onClick={() => receipt(row)}>
                                                    Receipt
                                                </Button>
                                            )}
                                            {canVoid && row.status === "Recorded" && (
                                                <Button
                                                    size="small"
                                                    color="error"
                                                    onClick={() =>
                                                    {
                                                        setVoiding(row);
                                                        setReason("");
                                                    }}
                                                >
                                                    Void
                                                </Button>
                                            )}
                                            {!row.receiptName && !(canVoid && row.status === "Recorded") && "—"}
                                        </Stack>
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                </TableContainer>
`;
source = source.slice(0, start) + table + source.slice(end);
fs.writeFileSync(file, source);
console.log("Spending cards replaced with an accessible, horizontally scrollable table.");
