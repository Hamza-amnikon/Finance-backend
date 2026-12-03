using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using SalesInvoiceService.API.DTOs;

namespace SalesInvoiceService.API.Services
{
    public sealed class InvoicePdfRenderer
    {
        private const double Left = 20;
        private const double Right = 575;
        private const double PageBottom = 778;
        private static readonly object FontResolverLock = new();

        private readonly IWebHostEnvironment _environment;
        private readonly XBrush _blue = new XSolidBrush(XColor.FromArgb(38, 125, 204));
        private readonly XBrush _cyan = new XSolidBrush(XColor.FromArgb(49, 191, 226));
        private readonly XBrush _purple = new XSolidBrush(XColor.FromArgb(65, 73, 155));
        private readonly XBrush _gray = new XSolidBrush(XColor.FromArgb(217, 217, 217));
        private readonly XPen _rule = new XPen(XColor.FromArgb(37, 132, 176), 1);

        private PdfDocument _document = null!;
        private XGraphics _graphics = null!;
        private PdfPage _page = null!;
        private XFont _body = null!;
        private XFont _small = null!;
        private XFont _strong = null!;
        private XFont _heading = null!;
        private SalesInvoiceResponseDto _invoice = null!;
        private double _y;

        public InvoicePdfRenderer(IWebHostEnvironment environment)
        {
            _environment = environment;
        }

        private InvoicePdfPaymentSummary? _paymentSummary;
        private SalesInvoicePaymentResponseDto? _paymentReceipt;
        private List<string> _receiptNotesOverflow = new();
        private bool _isEstimate;
        private SalesCreditNoteResponseDto? _creditNote;

        public byte[] RenderReceipt(
            SalesInvoiceResponseDto invoice,
            SalesInvoicePaymentResponseDto payment)
        {
            if (invoice.Issuer == null || string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            {
                throw new InvalidOperationException("Issued invoice details are incomplete.");
            }

            lock (FontResolverLock)
            {
                if (GlobalFontSettings.FontResolver == null)
                {
                    GlobalFontSettings.FontResolver = new InvoicePdfFontResolver(_environment);
                }
            }

            _body = new XFont("InvoiceVera", 8, XFontStyleEx.Regular);
            _small = new XFont("InvoiceVera", 7, XFontStyleEx.Regular);
            _strong = new XFont("InvoiceVera", 8, XFontStyleEx.Bold);
            _heading = new XFont("InvoiceVera", 12, XFontStyleEx.Bold);
            _invoice = invoice;
            _paymentReceipt = payment;
            _receiptNotesOverflow = new List<string>();
            _paymentSummary = null;
            _isEstimate = false;
            _creditNote = null;

            using var document = new PdfDocument();
            _document = document;
            _document.Info.Title = $"Payment Receipt {payment.PaymentNumber}";
            AddPage();
            DrawHeader();
            DrawReceiptClient();
            DrawReceiptDetails();
            _y = 760;
            DrawFooter();

            if (_receiptNotesOverflow.Count > 0)
            {
                AddPage();
                Text(
                    $"Payment Receipt {payment.PaymentNumber} (continued)",
                    Left,
                    40,
                    Right - Left,
                    20,
                    _heading,
                    _blue);
                _graphics.DrawLine(_rule, Left, 66, Right, 66);
                Text("Notes (continued)", Left, 82, 200, 15, _strong);
                var noteY = 105d;
                foreach (var line in _receiptNotesOverflow)
                {
                    Text(line, Left, noteY, Right - Left, 12, _small);
                    noteY += 12;
                }
                _y = 760;
                DrawFooter();
            }

            _graphics.Dispose();
            using var stream = new MemoryStream();
            document.Save(stream, false);
            return stream.ToArray();
        }

        public byte[] RenderCreditNote(
            SalesCreditNoteResponseDto creditNote,
            BranchInvoiceProfileFieldsDto issuer)
        {
            if (string.IsNullOrWhiteSpace(creditNote.CreditNoteNumber))
            {
                throw new InvalidOperationException("Only issued credit notes can be emailed.");
            }

            var document = new SalesInvoiceResponseDto
            {
                Id = creditNote.Id,
                InvoiceNumber = creditNote.CreditNoteNumber,
                ClientName = creditNote.ClientName,
                CompanyName = creditNote.CompanyName,
                BillingAddress = creditNote.BillingAddress,
                InvoiceDate = creditNote.CreditNoteDate,
                DueDate = creditNote.CreditNoteDate,
                Currency = creditNote.Currency,
                Branch = creditNote.Branch,
                SubTotal = creditNote.SubTotal,
                DiscountTotal = creditNote.DiscountTotal,
                TaxTotal = creditNote.TaxTotal,
                GrandTotal = creditNote.GrandTotal,
                Notes = creditNote.Notes,
                Issuer = issuer,
                Items = creditNote.Items.Select(item => new SalesInvoiceItemResponseDto
                {
                    Id = item.Id,
                    LineNumber = item.LineNumber,
                    ServiceName = item.ServiceName,
                    Description = item.Description,
                    Unit = item.Unit,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    DiscountEnabled = item.DiscountEnabled,
                    DiscountAmount = item.DiscountAmount,
                    TaxRate = item.TaxRate,
                    LineTotal = item.LineTotal
                }).ToList()
            };

            return Render(document, creditNote: creditNote);
        }

        public byte[] Render(
            SalesInvoiceResponseDto invoice,
            InvoicePdfPaymentSummary? paymentSummary = null,
            bool isEstimate = false,
            SalesCreditNoteResponseDto? creditNote = null)
        {
            if (invoice.Issuer == null || string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            {
                throw new InvalidOperationException("Issued invoice details are incomplete.");
            }

            lock (FontResolverLock)
            {
                if (GlobalFontSettings.FontResolver == null)
                {
                    GlobalFontSettings.FontResolver = new InvoicePdfFontResolver(_environment);
                }
            }

            _body = new XFont("InvoiceVera", 8, XFontStyleEx.Regular);
            _small = new XFont("InvoiceVera", 7, XFontStyleEx.Regular);
            _strong = new XFont("InvoiceVera", 8, XFontStyleEx.Bold);
            _heading = new XFont("InvoiceVera", 12, XFontStyleEx.Bold);
            _invoice = invoice;
            _paymentSummary = paymentSummary;
            _paymentReceipt = null;
            _isEstimate = isEstimate;
            _creditNote = creditNote;

            using var document = new PdfDocument();
            _document = document;
            _document.Info.Title = $"{(creditNote != null ? "Credit Note" : isEstimate ? "Estimate" : "Invoice")} {invoice.InvoiceNumber}";
            AddPage();

            DrawHeader();
            DrawClient();
            DrawTableHeader(274);
            _y = 304;
            DrawItems();
            DrawNotesAndBank();
            DrawBottom();
            DrawFooter();

            _graphics.Dispose();
            using var stream = new MemoryStream();
            document.Save(stream, false);
            return stream.ToArray();
        }

        private void AddPage()
        {
            if (_graphics != null)
            {
                _graphics.Dispose();
            }

            _page = _document.AddPage();
            _page.Size = PdfSharp.PageSize.A4;
            _graphics = XGraphics.FromPdfPage(_page);
        }

        private void AddContinuationPage(bool continueTable)
        {
            AddPage();
            Text(
                $"{(_creditNote != null ? "Credit Note" : _isEstimate ? "Estimate" : "Invoice")} {_invoice.InvoiceNumber} (continued)",
                Left,
                32,
                Right - Left,
                20,
                _heading,
                _blue);
            _graphics.DrawLine(_rule, Left, 59, Right, 59);
            _y = 75;

            if (continueTable)
            {
                DrawTableHeader(_y);
                _y += 30;
            }
        }

        private void DrawHeader()
        {
            // Same curves as CompanyDocumentHeader's 800 x 120 SVG.
            const double xScale = 595.0 / 800.0;
            const double yScale = 63.0 / 120.0;
            XPoint Point(double x, double y) => new(x * xScale, y * yScale);

            var purpleWave = new XGraphicsPath();
            purpleWave.AddLine(Point(220, 0), Point(800, 0));
            purpleWave.AddLine(Point(800, 0), Point(800, 58));
            purpleWave.AddBezier(
                Point(800, 58),
                Point(794, 108),
                Point(758, 122),
                Point(703, 112));
            purpleWave.AddBezier(
                Point(703, 112),
                Point(551, 82),
                Point(417, 16),
                Point(220, 0));
            purpleWave.CloseFigure();
            _graphics.DrawPath(_purple, purpleWave);

            var cyanWave = new XGraphicsPath();
            cyanWave.AddBezier(
                Point(442, 27),
                Point(551, -5),
                Point(650, 25),
                Point(723, 65));
            cyanWave.AddBezier(
                Point(723, 65),
                Point(753, 81),
                Point(780, 100),
                Point(800, 120));
            cyanWave.AddLine(Point(800, 120), Point(800, 58));
            cyanWave.AddBezier(
                Point(800, 58),
                Point(780, 111),
                Point(744, 126),
                Point(703, 112));
            cyanWave.AddBezier(
                Point(703, 112),
                Point(617, 91),
                Point(528, 52),
                Point(442, 27));
            cyanWave.CloseFigure();
            _graphics.DrawPath(_cyan, cyanWave);

            var logoPath = Path.Combine(
                _environment.ContentRootPath,
                "Assets",
                "amnikon-document-logo.jpg");
            using (var logo = XImage.FromFile(logoPath))
            {
                _graphics.DrawImage(logo, 37, 75, 120, 77);
            }

            var issuer = _invoice.Issuer!;
            var companyEnd = DrawWrapped(
                issuer.CompanyName,
                180,
                65,
                270,
                _heading,
                _blue,
                14);
            companyEnd = DrawWrapped(issuer.Address, 180, companyEnd + 2, 270, _small);

            if (!string.IsNullOrWhiteSpace(issuer.CompanyRegistrationNumber))
            {
                Text($"CR Number: {issuer.CompanyRegistrationNumber}", 180, companyEnd, 270, 10, _small);
                companyEnd += 11;
            }

            if (!string.IsNullOrWhiteSpace(issuer.TaxRegistrationNumber))
            {
                Text($"{TaxLabel()}: {issuer.TaxRegistrationNumber}", 180, companyEnd, 270, 10, _small);
            }

            var documentLabel = _paymentReceipt != null
                ? "PAYMENT RECEIPT"
                : _creditNote != null
                    ? "CREDIT NOTE#"
                    : _isEstimate
                        ? "ESTIMATE#"
                        : "INVOICE#";
            var documentNumber = _paymentReceipt?.PaymentNumber ?? _invoice.InvoiceNumber!;
            var documentDate = _paymentReceipt?.PaymentDate ?? _invoice.InvoiceDate;
            Text(documentLabel, 475, 99, 100, 11, _small, _blue);
            Text(documentNumber, 475, 111, 100, 24, _small);
            Text($"Date: {Date(documentDate)}", 475, 135, 100, 12, _small);
            if (_paymentReceipt != null)
            {
                Text(_paymentReceipt.Status, 475, 146, 100, 11, _small, _blue);
            }
            _graphics.DrawLine(_rule, Left, 161, Right, 161);
        }

        private void DrawReceiptClient()
        {
            var payment = _paymentReceipt!;
            Text("Received From,", 27, 175, 250, 12, _small);
            var clientName = string.IsNullOrWhiteSpace(_invoice.CompanyName)
                ? payment.ClientName
                : _invoice.CompanyName;
            var next = DrawWrapped(clientName, 27, 189, 280, _strong);
            if (!string.IsNullOrWhiteSpace(_invoice.CompanyName) &&
                !string.Equals(_invoice.CompanyName, payment.ClientName, StringComparison.Ordinal))
            {
                next = DrawWrapped(payment.ClientName, 27, next, 280, _small);
            }
            DrawWrapped(_invoice.BillingAddress, 27, next + 2, 295, _small);

            RightText($"Invoice: {payment.InvoiceNumber}", 345, 175, 223, _small);
            RightText($"Payment date: {Date(payment.PaymentDate)}", 345, 188, 223, _small);
            RightText($"Billing Branch: {payment.Branch}", 345, 201, 223, _small);
            RightText($"Currency: {payment.Currency}", 345, 214, 223, _small);
            _graphics.DrawLine(_rule, Left, 255, Right, 255);
        }

        private void DrawReceiptDetails()
        {
            var payment = _paymentReceipt!;
            Text("Payment Details", Left, 273, 200, 14, _strong);
            _graphics.DrawLine(XPens.Black, Left, 286, 92, 286);
            HeaderCell("Payment Mode", 20, 294, 130);
            HeaderCell("Reference", 158, 294, 130);
            HeaderCell("Receiving Bank", 296, 294, 130);
            HeaderCell("Amount Received", 434, 294, 141);

            _graphics.DrawRectangle(_gray, Left, 323, Right - Left, 29);
            Text(payment.PaymentMode, 28, 332, 114, 14, _small);
            Text(payment.Reference, 166, 332, 114, 14, _small);
            Text(payment.BankAccountName, 304, 332, 114, 14, _small);
            RightText($"{payment.Currency} {payment.Amount:N2}", 442, 332, 124, _strong);

            const double panelTop = 430;
            const double panelHeight = 115;
            _graphics.DrawRectangle(_gray, Left, panelTop, 265, panelHeight);
            _graphics.DrawRectangle(_gray, 300, panelTop, 275, panelHeight);
            Text("Notes", 29, panelTop + 10, 100, 12, _strong);
            _graphics.DrawLine(XPens.Black, 29, panelTop + 22, 53, panelTop + 22);
            var notes = string.IsNullOrWhiteSpace(payment.Notes) ? "-" : payment.Notes;
            var noteLines = Wrap(notes, 246, _small);
            var noteY = panelTop + 29;
            foreach (var line in noteLines.Take(6))
            {
                Text(line, 29, noteY, 246, 11, _small);
                noteY += 11;
            }
            _receiptNotesOverflow = noteLines.Skip(6).ToList();
            if (_receiptNotesOverflow.Count > 0)
            {
                Text("Notes continued on next page", 29, panelTop + 99, 246, 11, _small);
            }

            Text("Amount received", 309, panelTop + 13, 120, 12, _small);
            RightText($"{payment.Currency} {payment.Amount:N2}", 434, panelTop + 13, 132, _small);
            if (payment.BankAccountId.HasValue)
            {
                var bankCurrency = string.IsNullOrWhiteSpace(payment.BankCurrency)
                    ? payment.Currency
                    : payment.BankCurrency;
                Text("Bank charges", 309, panelTop + 31, 120, 12, _small);
                RightText($"{bankCurrency} {payment.BankChargeAmount:N2}", 434, panelTop + 31, 132, _small);
                Text("Actual bank credit", 309, panelTop + 49, 120, 12, _small);
                RightText(payment.BankAmount.HasValue
                    ? $"{bankCurrency} {payment.BankAmount.Value:N2}"
                    : "-", 434, panelTop + 49, 132, _small);
            }

            Text(
                "This receipt confirms the payment recorded against the invoice above.",
                Left,
                567,
                Right - Left,
                12,
                _small);
            Text(
                "The invoice shows its current outstanding balance.",
                Left,
                579,
                Right - Left,
                12,
                _small);
        }

        private void DrawClient()
        {
            Text(_creditNote != null ? "Credit To," : _isEstimate ? "Prepared For," : "Issued To,", 27, 175, 250, 12, _small);
            var clientName = string.IsNullOrWhiteSpace(_invoice.CompanyName)
                ? _invoice.ClientName
                : _invoice.CompanyName;
            var next = DrawWrapped(clientName, 27, 189, 280, _strong);
            if (!string.IsNullOrWhiteSpace(_invoice.CompanyName) &&
                !string.Equals(_invoice.CompanyName, _invoice.ClientName, StringComparison.Ordinal))
            {
                next = DrawWrapped(_invoice.ClientName, 27, next, 280, _small);
            }
            DrawWrapped(_invoice.BillingAddress, 27, next + 2, 295, _small);

            if (_creditNote != null)
            {
                RightText($"Invoice: {_creditNote.InvoiceNumber}", 345, 175, 223, _small);
                RightText($"Currency: {_invoice.Currency}", 345, 188, 223, _small);
                RightText($"Reason: {_creditNote.Reason}", 345, 201, 223, _small);
            }
            else
            {
                RightText(
                    $"{(_isEstimate ? "Valid until" : "Due date")}: {Date(_invoice.DueDate)}",
                    345,
                    175,
                    223,
                    _small);
                RightText($"Currency: {_invoice.Currency}", 345, 188, 223, _small);
                if (_invoice.ServicePeriodStart != null && _invoice.ServicePeriodEnd != null)
                {
                    RightText(
                        $"Service period: {Date(_invoice.ServicePeriodStart.Value)} - " +
                        Date(_invoice.ServicePeriodEnd.Value),
                        345,
                        201,
                        223,
                        _small);
                }
            }

            _graphics.DrawLine(_rule, Left, 255, Right, 255);
        }

        private void DrawTableHeader(double y)
        {
            HeaderCell("Item Description", 20, y, 261);
            HeaderCell("Quantity", 289, y, 58);
            HeaderCell(_creditNote != null ? "Rate / Credit" : "Unit Price", 355, y, 103);
            HeaderCell("Total", 466, y, 109);
        }

        private void HeaderCell(string label, double x, double y, double width)
        {
            _graphics.DrawRectangle(_blue, x, y, width, 21);
            Text(label, x, y + 6, width, 12, _small, XBrushes.White, XStringFormats.TopCenter);
        }

        private void DrawItems()
        {
            var firstPage = true;
            foreach (var item in _invoice.Items.OrderBy(item => item.LineNumber))
            {
                var descriptionLines = Wrap(item.Description, 242, _small);
                var nameLines = Wrap(item.ServiceName, 242, _strong);
                var detailLines =
                    (item.DiscountEnabled && item.DiscountAmount > 0 ? 1 : 0) +
                    (item.TaxRate > 0 ? 1 : 0);
                var height = Math.Max(
                    36 + Math.Max(0, detailLines - 1) * 11,
                    16 + nameLines.Count * 11 + descriptionLines.Count * 10);

                if (_y + height > 680)
                {
                    AddContinuationPage(true);
                    firstPage = false;
                }

                _graphics.DrawRectangle(_gray, Left, _y, Right - Left, height);
                var nameBottom = DrawWrapped(item.ServiceName, 27, _y + 6, 242, _strong);
                DrawWrapped(item.Description, 27, nameBottom, 242, _small);
                var creditItem = _creditNote?.Items.FirstOrDefault(row => row.Id == item.Id);
                CenterText(creditItem?.CreditAmount != null ? "Amount" : item.Quantity.ToString(CultureInfo.InvariantCulture), 289, _y + 7, 58, _body);
                CenterText(creditItem?.CreditAmount != null ? "adjustment" : UnitName(item.Unit), 289, _y + 21, 58, _small);
                CenterText(Money(creditItem?.CreditAmount ?? item.UnitPrice), 355, _y + 7, 103, _body);
                var priceLine = _y + 20;
                if (item.DiscountEnabled && item.DiscountAmount > 0)
                {
                    CenterText($"Discount: {Money(item.DiscountAmount)}", 355, priceLine, 103, _small);
                    priceLine += 11;
                }
                if (item.TaxRate > 0)
                {
                    CenterText($"Tax: {item.TaxRate:0.##}%", 355, priceLine, 103, _small);
                }
                CenterText(Money(item.LineTotal), 466, _y + 7, 109, _strong);
                _y += height;
            }

            if (firstPage && _y < 485)
            {
                _graphics.DrawRectangle(_gray, Left, _y, Right - Left, 485 - _y);
                _y = 485;
            }
        }

        private void DrawNotesAndBank()
        {
            var issuer = _invoice.Issuer!;
            var notes = _creditNote == null && string.IsNullOrWhiteSpace(_invoice.Notes)
                ? issuer.InvoiceNotes
                : _invoice.Notes;
            var bankDetails = new List<(string Label, string Value)>
            {
                ("Name on account", issuer.BankAccountName),
                ("Bank name", issuer.BankName),
                ("Account number", issuer.BankAccountNumber),
                ("IBAN", issuer.BankIban),
                ("SWIFT / BIC", issuer.BankSwiftCode)
            }.Where(row => _creditNote == null && !string.IsNullOrWhiteSpace(row.Value)).ToList();

            if (string.IsNullOrWhiteSpace(notes) && bankDetails.Count == 0)
            {
                _y += 20;
                return;
            }

            _y = Math.Max(_y + 16, _document.PageCount == 1 ? 500 : _y + 16);
            var notesHeight = string.IsNullOrWhiteSpace(notes)
                ? 0
                : 22 + Wrap(notes, Right - Left - 14, _small).Count * 11;
            var bankHeight = bankDetails.Count == 0 ? 0 : 21 + bankDetails.Count * 11;
            var height = Math.Max(76, notesHeight + bankHeight + 12);
            if (_document.PageCount == 1)
            {
                height = Math.Max(height, _paymentSummary == null ? 151 : 134);
            }
            if (_y + height + 112 > PageBottom)
            {
                AddContinuationPage(false);
            }

            _graphics.DrawRectangle(_gray, Left, _y, Right - Left, height);
            var line = _y + 9;
            if (!string.IsNullOrWhiteSpace(notes))
            {
                Text("Note:", 27, line, 280, 11, _strong);
                line = DrawWrapped(notes, 27, line + 12, Right - Left - 14, _small) + 8;
            }
            if (bankDetails.Count > 0)
            {
                Text("Bank Details for Wire Transfers:", 27, line, 330, 11, _strong);
                line += 14;
                foreach (var (label, value) in bankDetails)
                {
                    line = DrawWrapped($"{label}: {value}", 27, line, Right - Left - 14, _small);
                }
            }
            _y += height;
        }

        private void DrawBottom()
        {
            _y += 18;
            var issuer = _invoice.Issuer!;
            var leftHeight = 4.0;
            if (!string.IsNullOrWhiteSpace(_invoice.AdditionalTerms))
            {
                leftHeight += 18 + Wrap(_invoice.AdditionalTerms, 270, _small).Count * 11;
            }
            if (!string.IsNullOrWhiteSpace(issuer.TaxRegistrationNumber))
            {
                leftHeight += 13;
            }
            if (!string.IsNullOrWhiteSpace(_invoice.PreferredPaymentMode))
            {
                leftHeight += 13;
            }
            var totalRows = 2 + (_invoice.DiscountTotal > 0 ? 1 : 0) +
                (_invoice.TaxTotal > 0 ? 1 : 0) +
                (_paymentSummary == null ? 0 : 3);
            var totalsHeight = Math.Max(97, 15 + totalRows * 15 + 20);
            var sectionHeight = Math.Max(leftHeight, totalsHeight);
            if (_y + sectionHeight > PageBottom)
            {
                AddContinuationPage(false);
            }

            var leftLine = _y + 4;
            if (!string.IsNullOrWhiteSpace(_invoice.AdditionalTerms))
            {
                Text(_isEstimate ? "Terms & Conditions:" : "Invoice Notes:", Left, leftLine, 250, 12, _strong);
                leftLine = DrawWrapped(_invoice.AdditionalTerms, Left, leftLine + 13, 270, _small) + 5;
            }
            if (!string.IsNullOrWhiteSpace(issuer.TaxRegistrationNumber))
            {
                Text($"{TaxLabel()}: {issuer.TaxRegistrationNumber}", Left, leftLine, 270, 11, _small);
                leftLine += 13;
            }
            if (!string.IsNullOrWhiteSpace(_invoice.PreferredPaymentMode))
            {
                Text($"Preferred payment mode: {_invoice.PreferredPaymentMode}", Left, leftLine, 270, 11, _small);
            }

            var totalsX = 309.0;
            var totalsWidth = Right - totalsX;
            _graphics.DrawRectangle(_gray, totalsX, _y, totalsWidth, totalsHeight);
            var lineY = _y + 11;
            TotalRow("Subtotal", _invoice.SubTotal, totalsX, lineY, totalsWidth);
            lineY += 17;
            if (_invoice.DiscountTotal > 0)
            {
                TotalRow("Discount", _invoice.DiscountTotal, totalsX, lineY, totalsWidth);
                lineY += 17;
            }
            if (_invoice.TaxTotal > 0)
            {
                TotalRow("Tax", _invoice.TaxTotal, totalsX, lineY, totalsWidth);
                lineY += 17;
            }
            if (_paymentSummary == null)
            {
                TotalRow(_creditNote != null ? "Total Credit" : "Total", _invoice.GrandTotal, totalsX, _y + totalsHeight - 24, totalsWidth);
            }
            else
            {
                lineY += 7;
                TotalRow("Total", _invoice.GrandTotal, totalsX, lineY, totalsWidth);
                lineY += 17;
                TotalRow("This payment", _paymentSummary.PaymentAmount, totalsX, lineY, totalsWidth);
                lineY += 17;
                TotalRow("Paid to date", _paymentSummary.PaidAmount, totalsX, lineY, totalsWidth);
                TotalRow("Balance due", _paymentSummary.BalanceDue, totalsX, _y + totalsHeight - 24, totalsWidth);
            }
            _y += sectionHeight;
        }

        private void TotalRow(string label, decimal value, double x, double y, double width)
        {
            var font = label == "Total" || label == "Total Credit" || label == "Balance due" ? _strong : _small;
            Text(label, x + 9, y, 100, 12, font);
            RightText(Money(value), x + 110, y, width - 119, font);
        }

        private void DrawFooter()
        {
            var y = Math.Max(784, _y + 14);
            if (y > 810)
            {
                AddContinuationPage(false);
                y = 784;
            }
            _graphics.DrawLine(new XPen(XColor.FromArgb(65, 73, 155), 1), 70, y, 525, y);
            _graphics.DrawLine(new XPen(XColor.FromArgb(49, 191, 226), 1), 70, y + 3, 525, y + 3);
            var issuer = _invoice.Issuer!;
            var contact = string.Join(
                "     ",
                new[] { issuer.Phone, issuer.Email }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            CenterText(contact, 70, y + 12, 455, _small);
        }

        private string TaxLabel()
        {
            return _invoice.Issuer!.CountryCode switch
            {
                "IN" => "GSTIN",
                "AE" => "TRN",
                _ => "Tax registration number"
            };
        }

        private static string UnitName(global::SalesInvoiceService.API.Models.ServiceUnit unit)
        {
            return unit switch
            {
                (global::SalesInvoiceService.API.Models.ServiceUnit)0 => "Hour",
                (global::SalesInvoiceService.API.Models.ServiceUnit)1 => "Day",
                (global::SalesInvoiceService.API.Models.ServiceUnit)2 => "Month",
                (global::SalesInvoiceService.API.Models.ServiceUnit)3 => "Fixed fee",
                _ => unit.ToString()
            };
        }

        private string Money(decimal amount)
        {
            return $"{_invoice.Currency} {amount:N2}";
        }

        private static string Date(DateOnly date)
        {
            return date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        private void Text(
            string? value,
            double x,
            double y,
            double width,
            double height,
            XFont font,
            XBrush? brush = null,
            XStringFormat? alignment = null)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            _graphics.DrawString(
                value,
                font,
                brush ?? XBrushes.Black,
                new XRect(x, y, width, height),
                alignment ?? XStringFormats.TopLeft);
        }

        private void RightText(string value, double x, double y, double width, XFont font)
        {
            Text(value, x, y, width, 13, font, null, XStringFormats.TopRight);
        }

        private void CenterText(string value, double x, double y, double width, XFont font)
        {
            Text(value, x, y, width, 13, font, null, XStringFormats.TopCenter);
        }

        private double DrawWrapped(
            string? value,
            double x,
            double y,
            double width,
            XFont font,
            XBrush? brush = null,
            double lineHeight = 11)
        {
            foreach (var line in Wrap(value, width, font))
            {
                Text(line, x, y, width, lineHeight, font, brush);
                y += lineHeight;
            }
            return y;
        }

        private List<string> Wrap(string? value, double width, XFont font)
        {
            var lines = new List<string>();
            if (string.IsNullOrWhiteSpace(value))
            {
                return lines;
            }

            foreach (var paragraph in value.Replace("\r", "").Split('\n'))
            {
                var current = string.Empty;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = current.Length == 0 ? word : $"{current} {word}";
                    if (_graphics.MeasureString(candidate, font).Width > width && current.Length > 0)
                    {
                        lines.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                lines.Add(current);
            }
            return lines;
        }
    }
}
