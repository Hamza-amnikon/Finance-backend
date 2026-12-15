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
        private double _headerBottom = 161;

        private bool UsesWordDocumentLayout => _paymentReceipt == null;

        private double ContentBottom => UsesWordDocumentLayout ? 792 : PageBottom;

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
            var clientBottom = DrawReceiptClient();
            DrawReceiptDetails(clientBottom);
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
                ContactPerson = creditNote.ClientContactPerson ?? creditNote.ContactPerson,
                ClientPhone = creditNote.ClientPhone,
                ClientEmail = creditNote.ClientEmail,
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

            _body = new XFont("InvoiceVera", 10.5, XFontStyleEx.Regular);
            _small = new XFont("InvoiceVera", 10, XFontStyleEx.Regular);
            _strong = new XFont("InvoiceVera", 10.5, XFontStyleEx.Bold);
            _heading = new XFont("InvoiceVera", 16, XFontStyleEx.Bold);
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
            var clientBottom = DrawClient();
            var tableHeaderY = clientBottom + 19;
            DrawTableHeader(tableHeaderY);
            _y = tableHeaderY + 30;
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
            var yScale = (UsesWordDocumentLayout ? 98.0 : 63.0) / 120.0;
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
                if (UsesWordDocumentLayout)
                {
                    _graphics.DrawImage(logo, -6, 30, 198, 118);
                }
                else
                {
                    _graphics.DrawImage(logo, 37, 75, 120, 77);
                }
            }

            var issuer = _invoice.Issuer!;
            var companyEnd = DrawWrapped(
                issuer.CompanyName,
                UsesWordDocumentLayout ? 184 : 180,
                UsesWordDocumentLayout ? 68 : 65,
                270,
                _heading,
                _blue,
                UsesWordDocumentLayout ? 18 : 14);
            var companyX = UsesWordDocumentLayout ? 184 : 180;
            companyEnd = DrawWrapped(issuer.Address, companyX, companyEnd + 2, 270, _small);

            if (!string.IsNullOrWhiteSpace(issuer.CompanyRegistrationNumber))
            {
                Text($"CR Number: {issuer.CompanyRegistrationNumber}", companyX, companyEnd, 270, 14, _small);
                companyEnd += UsesWordDocumentLayout ? 14 : 11;
            }

            if (!string.IsNullOrWhiteSpace(issuer.TaxRegistrationNumber))
            {
                Text($"{TaxLabel()}: {issuer.TaxRegistrationNumber}", companyX, companyEnd, 270, 14, _small);
            }

            var documentLabel = _paymentReceipt != null
                ? "PAYMENT RECEIPT"
                : _creditNote != null
                    ? "CREDIT NOTE"
                    : _isEstimate
                        ? "ESTIMATE"
                        : "INVOICE";
            var documentNumber = _paymentReceipt?.PaymentNumber ?? _invoice.InvoiceNumber!;
            var documentDate = _paymentReceipt?.PaymentDate ?? _invoice.InvoiceDate;
            var numberX = UsesWordDocumentLayout ? 486 : 475;
            var numberWidth = Right - numberX;
            Text(documentLabel, numberX, UsesWordDocumentLayout ? 92 : 99, numberWidth, 14, _small, _blue);
            var numberY = UsesWordDocumentLayout ? 107d : 111d;
            var numberBottom = DrawDocumentNumber(documentNumber, numberX, numberY, numberWidth);
            var dateY = Math.Max(UsesWordDocumentLayout ? 122 : 135, numberBottom + 1);
            Text($"Date: {Date(documentDate)}", numberX, dateY, numberWidth, 14, _small);
            if (_paymentReceipt != null)
            {
                Text(_paymentReceipt.Status, 475, 146, 100, 11, _small, _blue);
            }
            _headerBottom = UsesWordDocumentLayout
                ? Math.Max(156, companyEnd + (string.IsNullOrWhiteSpace(issuer.TaxRegistrationNumber) ? 0 : 14) + 12)
                : 161;
            if (UsesWordDocumentLayout)
            {
                _headerBottom = Math.Max(_headerBottom, dateY + 25);
            }
            _graphics.DrawLine(_rule, Left, _headerBottom, Right, _headerBottom);
            if (UsesWordDocumentLayout)
            {
                _graphics.DrawLine(_rule, Left, _headerBottom + 2, Right, _headerBottom + 2);
            }
        }

        private double DrawReceiptClient()
        {
            var payment = _paymentReceipt!;
            Text("Received From,", 27, 175, 250, 12, _small);
            var clientName = string.IsNullOrWhiteSpace(_invoice.CompanyName)
                ? payment.ClientName
                : _invoice.CompanyName;
            var next = DrawWrapped(clientName, 27, 189, 280, _strong);
            var contactPerson = _invoice.ClientContactPerson ?? _invoice.ContactPerson;
            if (!string.IsNullOrWhiteSpace(contactPerson))
            {
                next = DrawWrapped(contactPerson, 27, next, 280, _small);
            }

            if (!string.IsNullOrWhiteSpace(_invoice.ClientPhone))
            {
                next = DrawWrapped(_invoice.ClientPhone, 27, next, 280, _small);
            }

            if (!string.IsNullOrWhiteSpace(_invoice.ClientEmail))
            {
                next = DrawWrapped(_invoice.ClientEmail, 27, next, 280, _small);
            }

            var addressBottom = DrawWrapped(_invoice.BillingAddress, 27, next + 2, 295, _small);

            RightText($"Invoice: {payment.InvoiceNumber}", 345, 175, 223, _small);
            RightText($"Payment date: {Date(payment.PaymentDate)}", 345, 188, 223, _small);
            RightText($"Billing Branch: {payment.Branch}", 345, 201, 223, _small);
            RightText($"Currency: {payment.Currency}", 345, 214, 223, _small);
            var clientBottom = Math.Max(255, addressBottom + 12);
            _graphics.DrawLine(_rule, Left, clientBottom, Right, clientBottom);
            return clientBottom;
        }

        private void DrawReceiptDetails(double clientBottom)
        {
            var detailLayout = _graphics.Save();
            _graphics.TranslateTransform(0, clientBottom - 255);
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
            _graphics.Restore(detailLayout);
        }

        private double DrawClient()
        {
            var clientLayout = _graphics.Save();
            if (UsesWordDocumentLayout)
            {
                _graphics.TranslateTransform(0, _headerBottom - 161);
            }
            Text(_creditNote != null ? "Credit To," : _isEstimate ? "Prepared For," : "Issued To,", 27, 175, 250, 12, _small);
            var clientName = string.IsNullOrWhiteSpace(_invoice.CompanyName)
                ? _invoice.ClientName
                : _invoice.CompanyName;
            var next = DrawWrapped(clientName, 27, 189, 280, _strong);
            if (!string.IsNullOrWhiteSpace(_invoice.ContactPerson))
            {
                next = DrawWrapped(_invoice.ContactPerson, 27, next, 280, _small);
            }
            else if (!_isEstimate && _creditNote == null && !string.IsNullOrWhiteSpace(_invoice.CompanyName) &&
                !string.Equals(_invoice.CompanyName, _invoice.ClientName, StringComparison.Ordinal))
            {
                next = DrawWrapped(_invoice.ClientName, 27, next, 280, _small);
            }
            if (!string.IsNullOrWhiteSpace(_invoice.ClientPhone))
            {
                next = DrawWrapped(_invoice.ClientPhone, 27, next, 280, _small);
            }

            if (!string.IsNullOrWhiteSpace(_invoice.ClientEmail))
            {
                next = DrawWrapped(_invoice.ClientEmail, 27, next, 280, _small);
            }

            var addressBottom = DrawWrapped(_invoice.BillingAddress, 27, next + 2, 295, _small);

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

            var clientBottom = Math.Max(UsesWordDocumentLayout ? 265 : 255, addressBottom + 12);
            _graphics.DrawLine(_rule, Left, clientBottom, Right, clientBottom);
            if (UsesWordDocumentLayout)
            {
                _graphics.DrawLine(_rule, Left, clientBottom + 2, Right, clientBottom + 2);
            }
            _graphics.Restore(clientLayout);
            return clientBottom + (UsesWordDocumentLayout ? _headerBottom - 161 : 0);
        }

        private void DrawTableHeader(double y)
        {
            if (UsesWordDocumentLayout)
            {
                HeaderCell("Item Description", 20, y, 251);
                HeaderCell("Quantity", 283, y, 87);
                HeaderCell(_creditNote != null ? "Rate / Credit" : "Unit Price", 382, y, 87);
                HeaderCell(_creditNote != null ? "Total Credit" : "Total", 481, y, 94);
                return;
            }
            HeaderCell("Item Description", 20, y, 261);
            HeaderCell("Quantity", 289, y, 58);
            HeaderCell(_creditNote != null ? "Rate / Credit" : "Unit Price", 355, y, 103);
            HeaderCell("Total", 466, y, 109);
        }

        private void HeaderCell(string label, double x, double y, double width)
        {
            _graphics.DrawRectangle(_blue, x, y, width, 21);
            Text(label, x, y + (UsesWordDocumentLayout ? 4 : 6), width, UsesWordDocumentLayout ? 14 : 12,
                UsesWordDocumentLayout ? _strong : _small, XBrushes.White, XStringFormats.TopCenter);
        }

        private void DrawItems()
        {
            var firstPage = true;
            var lineHeight = UsesWordDocumentLayout ? 14 : 11;
            var quantityX = UsesWordDocumentLayout ? 283 : 289;
            var quantityWidth = UsesWordDocumentLayout ? 87 : 58;
            var priceX = UsesWordDocumentLayout ? 382 : 355;
            var priceWidth = UsesWordDocumentLayout ? 87 : 103;
            var totalX = UsesWordDocumentLayout ? 481 : 466;
            var totalWidth = UsesWordDocumentLayout ? 94 : 109;
            var descriptionWidth = UsesWordDocumentLayout ? 255 : 242;
            foreach (var item in _invoice.Items.OrderBy(item => item.LineNumber))
            {
                var descriptionLines = Wrap(item.Description, descriptionWidth, _small);
                var nameLines = Wrap(item.ServiceName, descriptionWidth, _strong);
                var detailLines =
                    (item.DiscountEnabled && item.DiscountAmount > 0 ? 1 : 0) +
                    (item.TaxRate > 0 ? 1 : 0);
                var height = Math.Max(
                    (UsesWordDocumentLayout ? 44 : 36) + Math.Max(0, detailLines - 1) * lineHeight,
                    16 + nameLines.Count * lineHeight + descriptionLines.Count * (UsesWordDocumentLayout ? 14 : 10));

                if (_y + height > 680)
                {
                    AddContinuationPage(true);
                    firstPage = false;
                }

                _graphics.DrawRectangle(_gray, Left, _y, Right - Left, height);
                var nameBottom = DrawWrapped(item.ServiceName, 27, _y + 6, descriptionWidth, _strong);
                DrawWrapped(item.Description, 27, nameBottom, descriptionWidth, _small);
                var creditItem = _creditNote?.Items.FirstOrDefault(row => row.Id == item.Id);
                CenterText(creditItem?.CreditAmount != null ? "Amount" : item.Quantity.ToString(CultureInfo.InvariantCulture), quantityX, _y + 7, quantityWidth, _body);
                if (creditItem?.CreditAmount != null ||
                    item.Unit != global::SalesInvoiceService.API.Models.ServiceUnit.FixedFee)
                {
                    CenterText(creditItem?.CreditAmount != null ? "adjustment" : UnitName(item.Unit), quantityX, _y + 21, quantityWidth, _small);
                }
                CenterText(Money(creditItem?.CreditAmount ?? item.UnitPrice), priceX, _y + 7, priceWidth, _body);
                var priceLine = _y + 20;
                if (item.DiscountEnabled && item.DiscountAmount > 0)
                {
                    CenterText($"Discount: {Money(item.DiscountAmount)}", priceX, priceLine, priceWidth, _small);
                    priceLine += lineHeight;
                }
                if (item.TaxRate > 0)
                {
                    CenterText($"Tax: {item.TaxRate:0.##}%", priceX, priceLine, priceWidth, _small);
                }
                CenterText(Money(item.LineTotal), totalX, _y + 7, totalWidth, UsesWordDocumentLayout ? _body : _strong);
                _y += height;
            }

            var minimumItemsBottom = UsesWordDocumentLayout ? 505 : 485;
            if (firstPage && _y < minimumItemsBottom)
            {
                _graphics.DrawRectangle(_gray, Left, _y, Right - Left, minimumItemsBottom - _y);
                _y = minimumItemsBottom;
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
                (UsesWordDocumentLayout ? "Name on Account" : "Name on account", issuer.BankAccountName),
                (UsesWordDocumentLayout ? "Bank Name" : "Bank name", issuer.BankName),
                ("Account number", issuer.BankAccountNumber),
                ("IBAN", issuer.BankIban),
                (UsesWordDocumentLayout ? "BIC Code" : "SWIFT / BIC", issuer.BankSwiftCode)
            }.Where(row => _creditNote == null && !string.IsNullOrWhiteSpace(row.Value)).ToList();

            if (string.IsNullOrWhiteSpace(notes) && bankDetails.Count == 0)
            {
                _y += 20;
                return;
            }

            var panelGap = UsesWordDocumentLayout ? 18 : 16;
            var lineHeight = UsesWordDocumentLayout ? 14 : 11;
            var minimumNotesTop = UsesWordDocumentLayout ? 523 : 500;
            _y = Math.Max(_y + panelGap, _document.PageCount == 1 ? minimumNotesTop : _y + panelGap);
            var notesHeight = string.IsNullOrWhiteSpace(notes)
                ? 0
                : 22 + Wrap(notes, Right - Left - 14, _small).Count * lineHeight;
            var bankHeight = bankDetails.Count == 0 ? 0 : 21 + bankDetails.Count * lineHeight;
            var height = Math.Max(76, notesHeight + bankHeight + 12);
            if (_document.PageCount == 1)
            {
                height = Math.Max(height, UsesWordDocumentLayout ? 159 : _paymentSummary == null ? 151 : 134);
            }
            var summaryReserve = UsesWordDocumentLayout ? 108 : 112;
            if (_y + height + summaryReserve > ContentBottom)
            {
                AddContinuationPage(false);
            }

            _graphics.DrawRectangle(_gray, Left, _y, Right - Left, height);
            var line = _y + 9;
            if (!string.IsNullOrWhiteSpace(notes))
            {
                Text("Note:", 27, line, 280, lineHeight, _strong);
                line = DrawWrapped(notes, 27, line + (UsesWordDocumentLayout ? 16 : 12), Right - Left - 14, _small) + 8;
            }
            if (bankDetails.Count > 0)
            {
                Text("Bank Details for Wire Transfers:", 27, line, 330, lineHeight, _strong);
                line += lineHeight + 3;
                foreach (var (label, value) in bankDetails)
                {
                    line = DrawWrapped($"{label}: {value}", 27, line, Right - Left - 14, _small);
                }
            }
            _y += height;
        }

        private void DrawBottom()
        {
            _y += UsesWordDocumentLayout ? 22 : 18;
            var leftHeight = 4.0;
            if (!string.IsNullOrWhiteSpace(_invoice.AdditionalTerms))
            {
                leftHeight += 18 + Wrap(_invoice.AdditionalTerms, 270, _small).Count * (UsesWordDocumentLayout ? 14 : 11);
            }
            if (!string.IsNullOrWhiteSpace(_invoice.PreferredPaymentMode))
            {
                leftHeight += 13;
            }
            var totalRows = 2 + (_invoice.DiscountTotal > 0 ? 1 : 0) +
                (_invoice.TaxTotal > 0 ? 1 : 0) +
                (_paymentSummary == null ? 0 : 3);
            var totalsHeight = Math.Max(UsesWordDocumentLayout ? 86 : 97, 15 + totalRows * 15 + 20);
            var sectionHeight = Math.Max(leftHeight, totalsHeight);
            if (_y + sectionHeight > ContentBottom)
            {
                AddContinuationPage(false);
            }

            var leftLine = _y + 4;
            if (!string.IsNullOrWhiteSpace(_invoice.AdditionalTerms))
            {
                Text(_isEstimate ? "Terms & Conditions:" : "Invoice Notes:", Left, leftLine, 250, 14, UsesWordDocumentLayout ? _small : _strong);
                leftLine = DrawWrapped(_invoice.AdditionalTerms, Left, leftLine + (UsesWordDocumentLayout ? 15 : 13), 270, _small) + 5;
            }
            if (!string.IsNullOrWhiteSpace(_invoice.PreferredPaymentMode))
            {
                Text($"Preferred payment mode: {_invoice.PreferredPaymentMode}", Left, leftLine, 270, 11, _small);
            }

            var totalsX = UsesWordDocumentLayout ? 302.0 : 309.0;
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
                TotalRow("Total Amount", _invoice.GrandTotal, totalsX, lineY, totalsWidth);
                lineY += 17;
                TotalRow("Current Payment", _paymentSummary.PaymentAmount, totalsX, lineY, totalsWidth);
                lineY += 17;
                TotalRow("Total Received", _paymentSummary.PaidAmount, totalsX, lineY, totalsWidth);
                TotalRow("Balance due", _paymentSummary.BalanceDue, totalsX, _y + totalsHeight - 24, totalsWidth);
            }
            _y += sectionHeight;
        }

        private void TotalRow(string label, decimal value, double x, double y, double width)
        {
            var font = UsesWordDocumentLayout
                ? _body
                : label == "Total" || label == "Total Credit" || label == "Balance due" ? _strong : _small;
            Text(label, x + 9, y, 100, 12, font);
            RightText(Money(value), x + 110, y, width - 119, font);
        }

        private void DrawFooter()
        {
            var y = Math.Max(UsesWordDocumentLayout ? 808 : 784, _y + 14);
            if (y > 810)
            {
                AddContinuationPage(false);
                y = 784;
            }
            _graphics.DrawLine(new XPen(XColor.FromArgb(65, 73, 155), 1), 70, y, 525, y);
            _graphics.DrawLine(new XPen(XColor.FromArgb(49, 191, 226), 1), 70, y + 3, 525, y + 3);
            var issuer = _invoice.Issuer!;
            if (UsesWordDocumentLayout)
            {
                var contacts = new[] { (Value: issuer.Phone ?? "", Phone: true), (Value: issuer.Email ?? "", Phone: false) }
                    .Where(contact => !string.IsNullOrWhiteSpace(contact.Value))
                    .ToList();
                var contactWidth = contacts.Sum(contact => _graphics.MeasureString(contact.Value, _strong).Width + 17);
                contactWidth += Math.Max(0, contacts.Count - 1) * 24;
                var contactX = (595 - contactWidth) / 2;
                var iconPen = new XPen(XColors.Black, 1);

                foreach (var contact in contacts)
                {
                    if (contact.Phone)
                    {
                        var handset = new XGraphicsPath();
                        handset.AddLines(new[]
                        {
                            new XPoint(contactX + 2, y + 13),
                            new XPoint(contactX + 1, y + 16),
                            new XPoint(contactX + 3, y + 20),
                            new XPoint(contactX + 7, y + 23),
                            new XPoint(contactX + 10, y + 22)
                        });
                        _graphics.DrawPath(new XPen(XColors.Black, 2), handset);
                    }
                    else
                    {
                        _graphics.DrawRectangle(iconPen, contactX, y + 14, 11, 8);
                        _graphics.DrawLine(iconPen, contactX, y + 14, contactX + 5.5, y + 18);
                        _graphics.DrawLine(iconPen, contactX + 5.5, y + 18, contactX + 11, y + 14);
                    }

                    Text(contact.Value, contactX + 17, y + 12, 300, 14, _strong);
                    contactX += _graphics.MeasureString(contact.Value, _strong).Width + 41;
                }

                return;
            }
            var footerContact = string.Join(
                "     ",
                new[] { issuer.Phone, issuer.Email }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            CenterText(footerContact, 70, y + 12, 455, _small);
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
            return date.ToString("dd/MMM/yyyy", CultureInfo.InvariantCulture);
        }

        private double DrawDocumentNumber(string number, double x, double y, double width)
        {
            var measuredWidth = _graphics.MeasureString(number, _small).Width;
            if (measuredWidth <= width)
            {
                Text(number, x, y, width, 14, _small);
                return y + (UsesWordDocumentLayout ? 14 : 11);
            }

            var fittedSize = _small.Size * width / measuredWidth;
            if (fittedSize >= 7)
            {
                var fittedFont = new XFont("InvoiceVera", fittedSize, XFontStyleEx.Regular);
                Text(number, x, y, width, 14, fittedFont);
                return y + (UsesWordDocumentLayout ? 14 : 11);
            }

            var line = string.Empty;
            var lineHeight = UsesWordDocumentLayout ? 14d : 11d;
            foreach (var character in number)
            {
                if (line.Length > 0 && _graphics.MeasureString(line + character, _small).Width > width)
                {
                    Text(line, x, y, width, lineHeight, _small);
                    y += lineHeight;
                    line = string.Empty;
                }
                line += character;
            }
            Text(line, x, y, width, lineHeight, _small);
            return y + lineHeight;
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
            if (UsesWordDocumentLayout && lineHeight == 11)
            {
                lineHeight = 14;
            }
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
