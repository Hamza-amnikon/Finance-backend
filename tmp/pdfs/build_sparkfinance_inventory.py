from pathlib import Path

from reportlab.lib import colors
from reportlab.lib.enums import TA_CENTER, TA_LEFT
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.lib.units import mm
from reportlab.platypus import (
    HRFlowable,
    KeepTogether,
    Paragraph,
    SimpleDocTemplate,
    Spacer,
    Table,
    TableStyle,
)


OUTPUT = Path(__file__).resolve().parents[2] / "output" / "pdf" / "SparkFinance-Table-Inventory-2026-11-30.pdf"
OUTPUT.parent.mkdir(parents=True, exist_ok=True)

SECTIONS = [
    ("Accounting", [
        ("accounting.Accounts", 84, "Chart of accounts: company, code, name, type, hierarchy and status."),
        ("accounting.JournalEntries", 6, "Journal headers: date, source, status, totals and posting details."),
        ("accounting.JournalEntryLines", 14, "Debit and credit lines linked to journals and accounts."),
        ("accounting.TaxRates", 1, "Company tax rates, components and effective dates."),
        ("accounting.TaxTypes", 2, "Tax categories, countries and treatments."),
        ("accounting.__AccountingMigrationsHistory", 5, "Applied accounting database migrations."),
    ]),
    ("Organization, clients and locations", [
        ("amnikon.Branches", 2, "Branch and company profiles, addresses, invoice and bank details."),
        ("dbo.ClientMaster", 3, "Client contact, billing, location, branch and currency details."),
        ("dbo.countrymasters", 61, "Country, state, city, location code, currency and time zone reference data."),
        ("dbo.__EFMigrationsHistory", 7, "Applied migrations for the dbo schema."),
    ]),
    ("Banking", [
        ("banking.BankTransactions", 10, "Bank money in and out, posting and reversal details."),
        ("banking.BankTransfers", 1, "Transfers between source and destination bank accounts."),
        ("banking.BankReconciliations", 0, "Reconciliation periods and statement balances."),
        ("banking.BankStatementLines", 0, "Statement lines and matches to bank transactions."),
        ("banking.InternalPaymentRequests", 1, "Requests between companies, receiving bank and approval status."),
        ("banking.InternalPaymentRequestLines", 1, "Purpose and amount lines for internal requests."),
        ("banking.InternalPaymentRequestTransfers", 1, "Links from requests to completed bank transfers."),
        ("banking.PaymentBankingLinks", 8, "Links among payments, bank transactions and accounting journals."),
        ("banking.PaymentBankingSettings", 1, "Banking integration setting."),
        ("banking.__BankingMigrationsHistory", 10, "Applied banking database migrations."),
    ]),
    ("Estimates and expenses", [
        ("estimates.SalesEstimates", 1, "Estimate headers, clients, dates, totals and status."),
        ("estimates.SalesEstimateItems", 1, "Estimate services, quantities, prices, discounts and tax."),
        ("estimates.EstimateNumberCounters", 1, "Last estimate number for a period."),
        ("estimates.__EFMigrationsHistory", 4, "Applied estimate database migrations."),
        ("expenses.Companies", 2, "Company reference data used by expense services."),
        ("expenses.BankAccounts", 2, "Bank accounts used by finance services, balances and ledger links."),
        ("expenses.Expenses", 3, "Recorded expenses, suppliers, amounts and status."),
        ("expenses.Receipts", 0, "Receipt files attached to expenses."),
        ("expenses.ExpenseClaims", 0, "Employee reimbursement claims and workflow status."),
        ("expenses.ExpenseClaimReceipts", 0, "Receipt files attached to claims."),
        ("expenses.ExpenseClaimHistory", 0, "Claim approval and payment history."),
        ("expenses.__ExpenseMigrationsHistory", 3, "Applied expense database migrations."),
    ]),
    ("Purchases", [
        ("purchases.VendorMaster", 1, "Vendor contact, banking, branch, currency and payment terms."),
        ("purchases.PurchaseOrders", 1, "Purchase order headers, vendors, terms, totals and status."),
        ("purchases.PurchaseOrderItems", 1, "Purchase order item or service lines."),
        ("purchases.PurchaseOrderNumberCounters", 1, "Purchase order numbering."),
        ("purchases.Bills", 2, "Vendor bills, due dates, payment terms, totals and status."),
        ("purchases.BillItems", 2, "Bill item or service lines."),
        ("purchases.BillNumberCounters", 1, "Bill numbering."),
        ("purchases.PaymentsMade", 3, "Payments recorded against vendor bills."),
        ("purchases.PaymentMadeNumberCounters", 1, "Vendor payment numbering."),
        ("purchases.VendorCredits", 0, "Vendor credit notes."),
        ("purchases.VendorCreditItems", 0, "Vendor credit item lines."),
        ("purchases.VendorCreditApplications", 0, "Vendor credits applied to bills."),
        ("purchases.VendorCreditNumberCounters", 0, "Vendor credit numbering."),
        ("purchases.__BillMigrationsHistory", 5, "Applied bill database migrations."),
        ("purchases.__PaymentMadeMigrationsHistory", 2, "Applied vendor payment database migrations."),
        ("purchases.__PurchaseOrderMigrationsHistory", 4, "Applied purchase order database migrations."),
        ("purchases.__VendorCreditMigrationsHistory", 2, "Applied vendor credit database migrations."),
        ("purchases.__VendorMigrationsHistory", 1, "Applied vendor database migrations."),
    ]),
    ("Sales", [
        ("sales.CurrencyMasters", 3, "Active currency reference data: AED, INR and USD."),
        ("sales.PaymentModes", 4, "Active payment modes: Cash, Cheque, NEFT and RTGS."),
        ("sales.SalesInvoices", 4, "Invoice headers, clients, dates, terms, totals and status."),
        ("sales.SalesInvoiceItems", 4, "Invoice service lines, discounts and tax."),
        ("sales.SalesInvoicePayments", 3, "Payments received against invoices."),
        ("sales.InvoiceNumberCounters", 1, "Invoice numbering."),
        ("sales.SalesCreditNotes", 0, "Customer credit notes."),
        ("sales.SalesCreditNoteItems", 0, "Customer credit note lines."),
        ("sales.CreditNoteNumberCounters", 0, "Credit note numbering."),
        ("sales.CustomerCreditApplications", 0, "Customer credits applied to invoices."),
        ("sales.OrganizationProfiles", 0, "Organization profile records."),
        ("sales.__EFMigrationsHistory", 20, "Applied sales database migrations."),
    ]),
    ("Exchange rates, access and audit", [
        ("finance.DailyExchangeRates", 9, "Saved daily currency rates and source dates."),
        ("finance.ExchangeRateChecks", 3, "Exchange rate job results and errors."),
        ("security.Users", 5, "Finance users, Microsoft identity and assigned roles."),
        ("security.Roles", 6, "Admin, CA-Dubai, CA-Turbhe, CEO, General Manager and Manager."),
        ("security.Permissions", 37, "Finance pages and permission definitions."),
        ("security.RolePermissions", 443, "Actions assigned to roles, including company scope."),
        ("security.__PermissionMigrationsHistory", 5, "Applied permission database migrations."),
        ("security.__RoleMigrationsHistory", 2, "Applied role database migrations."),
        ("audit.Events", 264614, "Audit events: actor, action, entity, time and before/after data."),
    ]),
]

assert sum(len(rows) for _, rows in SECTIONS) == 71

NAVY = colors.HexColor("#12234F")
BLUE = colors.HexColor("#2856BD")
PALE = colors.HexColor("#F2F6FC")
LINE = colors.HexColor("#DCE5F2")
MUTED = colors.HexColor("#53627C")

styles = getSampleStyleSheet()
styles.add(ParagraphStyle(name="TitleCustom", fontName="Helvetica-Bold", fontSize=18, leading=22, textColor=NAVY, spaceAfter=8))
styles.add(ParagraphStyle(name="IntroCustom", fontName="Helvetica", fontSize=9, leading=13, textColor=MUTED, spaceAfter=8))
styles.add(ParagraphStyle(name="SectionCustom", fontName="Helvetica-Bold", fontSize=11, leading=14, textColor=BLUE, spaceBefore=15, spaceAfter=6))
styles.add(ParagraphStyle(name="CellCustom", fontName="Helvetica", fontSize=7.6, leading=10.5, textColor=NAVY))
styles.add(ParagraphStyle(name="TableNameCustom", fontName="Helvetica-Bold", fontSize=7.5, leading=10.5, textColor=NAVY))
styles.add(ParagraphStyle(name="TableNameLongCustom", fontName="Helvetica-Bold", fontSize=6.5, leading=10.5, textColor=NAVY))
styles.add(ParagraphStyle(name="HeaderCustom", fontName="Helvetica-Bold", fontSize=8, leading=10, textColor=colors.white))


def footer(canvas, document):
    canvas.saveState()
    width, _ = A4
    canvas.setStrokeColor(LINE)
    canvas.line(44, 35, width - 44, 35)
    canvas.setFont("Helvetica", 7.5)
    canvas.setFillColor(MUTED)
    canvas.drawString(44, 23, "SparkFinance | Read-only database inventory | 30 Nov 2026")
    canvas.drawRightString(width - 44, 23, f"Page {document.page}")
    canvas.restoreState()


document = SimpleDocTemplate(
    str(OUTPUT),
    pagesize=A4,
    leftMargin=44,
    rightMargin=44,
    topMargin=45,
    bottomMargin=48,
    title="SparkFinance Database Table Inventory",
    author="MERIT Finance",
)

story = [
    Paragraph("SparkFinance database tables", styles["TitleCustom"]),
    Paragraph("SQL Server 172.31.4.3:1433  |  71 tables  |  Read-only catalog snapshot: 30 November 2026", styles["IntroCustom"]),
    HRFlowable(width="100%", thickness=1, color=LINE),
    Spacer(1, 10),
    Paragraph("This report lists every user table, its approximate row count and what its columns are used for. Counts may change as records are added. No client, user or transaction rows are reproduced. Tables beginning with __ store applied database migrations.", styles["IntroCustom"]),
]

for heading, rows in SECTIONS:
    header = [
        Paragraph("Table", styles["HeaderCustom"]),
        Paragraph("Rows", styles["HeaderCustom"]),
        Paragraph("Contains", styles["HeaderCustom"]),
    ]
    data = [header]
    for name, count, description in rows:
        data.append([
            Paragraph(name, styles["TableNameLongCustom"] if len(name) > 40 else styles["TableNameCustom"]),
            Paragraph(f"{count:,}", styles["CellCustom"]),
            Paragraph(description, styles["CellCustom"]),
        ])
    table = Table(data, colWidths=[179, 43, 280], repeatRows=1, hAlign="LEFT")
    table.setStyle(TableStyle([
        ("BACKGROUND", (0, 0), (-1, 0), NAVY),
        ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.white, PALE]),
        ("VALIGN", (0, 0), (-1, -1), "TOP"),
        ("LINEBELOW", (0, 0), (-1, 0), 0.5, NAVY),
        ("LINEBELOW", (0, 1), (-1, -2), 0.3, LINE),
        ("LEFTPADDING", (0, 0), (-1, -1), 7),
        ("RIGHTPADDING", (0, 0), (-1, -1), 7),
        ("TOPPADDING", (0, 0), (-1, -1), 6),
        ("BOTTOMPADDING", (0, 0), (-1, -1), 6),
    ]))
    story.append(KeepTogether([
        Paragraph(heading, styles["SectionCustom"]),
        table,
    ]) if len(rows) <= 6 else Paragraph(heading, styles["SectionCustom"]))
    if len(rows) > 6:
        story.append(table)

document.build(story, onFirstPage=footer, onLaterPages=footer)
print(OUTPUT)
