using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PurchaseOrderService.API.DTOs;
using PurchaseOrderService.API.Models;

namespace PurchaseOrderService.API.Services
{
    public sealed class PurchaseOrderPdfRenderer
    {
        private static readonly object FontLock = new();
        private readonly XBrush _blue = new XSolidBrush(XColor.FromArgb(38, 125, 204));
        private readonly XBrush _cyan = new XSolidBrush(XColor.FromArgb(49, 191, 226));
        private readonly XBrush _purple = new XSolidBrush(XColor.FromArgb(65, 73, 155));
        private readonly XBrush _gray = new XSolidBrush(XColor.FromArgb(217, 217, 217));
        private readonly XPen _rule = new(XColor.FromArgb(37, 132, 176), 1);

        private PdfDocument _document = null!;
        private XGraphics _graphics = null!;
        private XFont _small = null!;
        private XFont _body = null!;
        private XFont _bold = null!;
        private XFont _heading = null!;
        private PurchaseOrderResponseDto _order = null!;
        private PurchaseBranchLookup _branch = null!;
        private double _y;

        public byte[] Render(PurchaseOrderResponseDto order, PurchaseBranchLookup branch)
        {
            if (order.Status != PurchaseOrderStatus.Issued ||
                string.IsNullOrWhiteSpace(order.PurchaseOrderNumber))
            {
                throw new InvalidOperationException("Only an issued purchase order can be emailed.");
            }

            lock (FontLock)
            {
                if (GlobalFontSettings.FontResolver == null)
                {
                    GlobalFontSettings.FontResolver = new PurchaseOrderFontResolver();
                }
            }

            _small = new XFont("PurchaseOrderVera", 7, XFontStyleEx.Regular);
            _body = new XFont("PurchaseOrderVera", 8, XFontStyleEx.Regular);
            _bold = new XFont("PurchaseOrderVera", 8, XFontStyleEx.Bold);
            _heading = new XFont("PurchaseOrderVera", 12, XFontStyleEx.Bold);
            _order = order;
            _branch = branch;

            using var document = new PdfDocument();
            _document = document;
            _document.Info.Title = $"Purchase Order {order.PurchaseOrderNumber}";
            AddPage();
            DrawHeader();
            DrawVendor();
            DrawItems();
            DrawNotesAndTotals();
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

            var page = _document.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            _graphics = XGraphics.FromPdfPage(page);
            _y = 48;
        }

        private void NextPage(bool table)
        {
            DrawFooter();
            AddPage();
            Text($"Purchase Order {_order.PurchaseOrderNumber} (continued)", 20, 30, 550, _heading, _blue);
            _graphics.DrawLine(_rule, 20, 55, 575, 55);
            _y = 70;
            if (table)
            {
                DrawTableHeader();
            }
        }

        private void DrawHeader()
        {
            const double xScale = 595.0 / 800.0;
            const double yScale = 63.0 / 120.0;
            XPoint Point(double x, double y) => new(x * xScale, y * yScale);

            var purpleWave = new XGraphicsPath();
            purpleWave.AddLine(Point(220, 0), Point(800, 0));
            purpleWave.AddLine(Point(800, 0), Point(800, 58));
            purpleWave.AddBezier(Point(800, 58), Point(794, 108), Point(758, 122), Point(703, 112));
            purpleWave.AddBezier(Point(703, 112), Point(551, 82), Point(417, 16), Point(220, 0));
            purpleWave.CloseFigure();
            _graphics.DrawPath(_purple, purpleWave);

            var cyanWave = new XGraphicsPath();
            cyanWave.AddBezier(Point(442, 27), Point(551, -5), Point(650, 25), Point(723, 65));
            cyanWave.AddBezier(Point(723, 65), Point(753, 81), Point(780, 100), Point(800, 120));
            cyanWave.AddLine(Point(800, 120), Point(800, 58));
            cyanWave.AddBezier(Point(800, 58), Point(780, 111), Point(744, 126), Point(703, 112));
            cyanWave.AddBezier(Point(703, 112), Point(617, 91), Point(528, 52), Point(442, 27));
            cyanWave.CloseFigure();
            _graphics.DrawPath(_cyan, cyanWave);

            var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "amnikon-document-logo.jpg");
            using (var logo = XImage.FromFile(logoPath))
            {
                _graphics.DrawImage(logo, 36, 71, 120, 77);
            }

            var companyName = string.IsNullOrWhiteSpace(_branch.CompanyName)
                ? _branch.Name
                : _branch.CompanyName;
            var companyBottom = Wrapped(companyName, 180, 65, 270, _heading, 14, _blue);
            companyBottom = Wrapped(_branch.Address, 180, companyBottom + 2, 270, _small, 11);
            if (!string.IsNullOrWhiteSpace(_branch.CompanyRegistrationNumber))
            {
                Text($"CR Number: {_branch.CompanyRegistrationNumber}", 180, companyBottom, 270, _small);
                companyBottom += 11;
            }
            if (!string.IsNullOrWhiteSpace(_branch.TaxRegistrationNumber))
            {
                var taxLabel = _branch.CountryCode switch
                {
                    "IN" => "GSTIN",
                    "AE" => "TRN",
                    _ => "Tax registration number"
                };
                Text($"{taxLabel}: {_branch.TaxRegistrationNumber}", 180, companyBottom, 270, _small);
            }

            Text("PURCHASE ORDER", 468, 96, 108, _small, _blue);
            var numberWidth = _graphics.MeasureString(_order.PurchaseOrderNumber!, _small).Width;
            var numberFont = numberWidth > 108
                ? new XFont("PurchaseOrderVera", 7 * 108 / numberWidth, XFontStyleEx.Regular)
                : _small;
            Text(_order.PurchaseOrderNumber, 468, 109, 108, numberFont);
            Text($"Date: {Date(_order.OrderDate)}", 468, 122, 108, _small);
            Text("Issued", 468, 135, 108, _small, _blue);
            _graphics.DrawLine(_rule, 20, 161, 575, 161);
        }

        private void DrawVendor()
        {
            Text("Vendor,", 27, 175, 250, _small);
            var vendorName = string.IsNullOrWhiteSpace(_order.CompanyName)
                ? _order.VendorName
                : _order.CompanyName;
            var bottom = Wrapped(vendorName, 27, 189, 285, _bold);
            if (!string.IsNullOrWhiteSpace(_order.VendorContactPerson))
            {
                bottom = Wrapped(_order.VendorContactPerson, 27, bottom, 285, _small);
            }

            if (!string.IsNullOrWhiteSpace(_order.VendorPhone))
            {
                bottom = Wrapped(_order.VendorPhone, 27, bottom, 285, _small);
            }

            if (!string.IsNullOrWhiteSpace(_order.VendorEmail))
            {
                bottom = Wrapped(_order.VendorEmail, 27, bottom, 285, _small);
            }

            bottom = Wrapped(_order.BillingAddress, 27, bottom + 2, 290, _small);

            Right($"Expected delivery: {(_order.ExpectedDeliveryDate.HasValue ? Date(_order.ExpectedDeliveryDate.Value) : "—")}", 340, 175, 228, _small);
            Right($"Reference: {_order.Reference}", 340, 188, 228, _small);
            Right($"Payment terms: {_order.PaymentTerms}", 340, 201, 228, _small);
            Right($"Currency: {_order.Currency}", 340, 214, 228, _small);
            var vendorBottom = Math.Max(255, bottom + 12);
            _graphics.DrawLine(_rule, 20, vendorBottom, 575, vendorBottom);
            _y = vendorBottom + 15;

            if (!string.IsNullOrWhiteSpace(_order.ShippingAddress))
            {
                Text("Delivery Address", 20, _y, 230, _bold);
                _y = Wrapped(_order.ShippingAddress, 20, _y + 16, 540, _small) + 14;
            }
        }

        private void DrawTableHeader()
        {
            var hasDiscount = _order.Items.Any(item => item.DiscountAmount > 0);
            var columns = hasDiscount
                ? new (string Label, double X, double Width)[]
                {
                    ("Item / Service", 20, 155),
                    ("Qty / Unit", 182, 70),
                    ("Rate", 259, 70),
                    ("Discount", 336, 70),
                    ("Tax", 413, 70),
                    ("Amount", 490, 85)
                }
                : new (string Label, double X, double Width)[]
                {
                    ("Item / Service", 20, 162),
                    ("Qty / Unit", 189, 88),
                    ("Rate", 284, 88),
                    ("Tax", 379, 88),
                    ("Amount", 474, 101)
                };

            foreach (var (label, x, width) in columns)
            {
                _graphics.DrawRectangle(_blue, x, _y, width, 22);
                _graphics.DrawString(label, _small, XBrushes.White,
                    new XRect(x + 2, _y + 5, width - 4, 13), XStringFormats.TopCenter);
            }
            _y += 27;
        }

        private void DrawItems()
        {
            var hasDiscount = _order.Items.Any(item => item.DiscountAmount > 0);
            var descriptionWidth = hasDiscount ? 145 : 150;
            DrawTableHeader();
            var itemsTop = _y;
            foreach (var item in _order.Items.OrderBy(item => item.LineNumber))
            {
                var descriptionLines = Wrap(item.Description, descriptionWidth, _small);
                var rowHeight = Math.Max(36, 23 + descriptionLines.Count * 11);
                if (_y + rowHeight > 735)
                {
                    NextPage(true);
                    itemsTop = _y;
                }

                _graphics.DrawRectangle(_gray, 20, _y, 555, rowHeight);
                Text(item.ItemName, 28, _y + 5, descriptionWidth, _bold);
                var descriptionY = _y + 18;
                foreach (var line in descriptionLines)
                {
                    Text(line, 28, descriptionY, descriptionWidth, _small);
                    descriptionY += 11;
                }
                Text(item.Quantity.ToString("0.####", CultureInfo.InvariantCulture), hasDiscount ? 198 : 215, _y + 5, 55, _small);
                if (item.Unit != PurchaseUnit.FixedFee)
                {
                    Text(item.Unit.ToString(), hasDiscount ? 190 : 208, _y + 18, 70, _small);
                }
                Text(Money(item.UnitPrice), hasDiscount ? 268 : 294, _y + 5, 88, _small);
                if (hasDiscount && item.DiscountAmount > 0)
                {
                    Text(Money(item.DiscountAmount), 341, _y + 5, 70, _small);
                }
                Text($"{item.TaxRate:0.##}%", hasDiscount ? 431 : 410, _y + 5, 55, _small);
                Text(Money(item.TaxAmount), hasDiscount ? 425 : 402, _y + 18, 75, _small);
                Right(Money(item.LineTotal), 480, _y + 5, 87, _bold);
                _y += rowHeight;
            }

            if (_y < itemsTop + 185 && itemsTop + 185 < 735)
            {
                _graphics.DrawRectangle(_gray, 20, _y, 555, itemsTop + 185 - _y);
                _y = itemsTop + 185;
            }
        }

        private void DrawNotesAndTotals()
        {
            var notes = new List<(string Title, string Value)>();
            if (!string.IsNullOrWhiteSpace(_order.Notes))
            {
                notes.Add(("Notes", _order.Notes));
            }
            if (!string.IsNullOrWhiteSpace(_order.AdditionalTerms))
            {
                notes.Add(("Additional Terms", _order.AdditionalTerms));
            }

            var extraTotals = (_order.DiscountTotal > 0 ? 1 : 0) +
                (_order.TaxTotal > 0 ? 1 : 0);
            var panelHeight = 86 + extraTotals * 17;
            if (_y + panelHeight + 30 > 745)
            {
                NextPage(false);
            }
            _y += 18;
            var totalsY = _y;
            _graphics.DrawRectangle(_gray, 20, totalsY, 265, panelHeight);
            _graphics.DrawRectangle(_gray, 300, totalsY, 275, panelHeight);
            Text("Subtotal", 309, totalsY + 10, 110, _small);
            Right(Money(_order.SubTotal), 440, totalsY + 10, 126, _small);
            var totalLineY = totalsY + 27;
            if (_order.DiscountTotal > 0)
            {
                Text("Discount", 309, totalLineY, 110, _small);
                Right(Money(_order.DiscountTotal), 440, totalLineY, 126, _small);
                totalLineY += 17;
            }
            if (_order.TaxTotal > 0)
            {
                Text("Tax", 309, totalLineY, 110, _small);
                Right(Money(_order.TaxTotal), 440, totalLineY, 126, _small);
                totalLineY += 17;
            }
            _graphics.DrawLine(XPens.Gray, 309, totalLineY + 12, 566, totalLineY + 12);
            Text("Total Amount", 309, totalLineY + 24, 110, _bold);
            Right(Money(_order.GrandTotal), 440, totalLineY + 24, 126, _bold);

            if (notes.Count == 0)
            {
                Text("Purchase order", 29, totalsY + 11, 246, _small);
            }

            var notesY = totalsY + 10;
            foreach (var (title, value) in notes)
            {
                if (notesY > totalsY + panelHeight - 16)
                {
                    NextPage(false);
                    notesY = _y;
                }
                Text(title, 29, notesY, 246, _bold);
                notesY += 16;
                foreach (var line in Wrap(value, 246, _small))
                {
                    if (notesY > 735)
                    {
                        NextPage(false);
                        notesY = _y;
                    }
                    Text(line, 29, notesY, 246, _small);
                    notesY += 11;
                }
                notesY += 9;
            }
        }

        private void DrawFooter()
        {
            _graphics.DrawLine(_rule, 70, 770, 525, 770);
            Text(_branch.Phone, 185, 779, 115, _small);
            Text(_branch.Email, 310, 779, 230, _small);
        }

        private void Text(string? value, double x, double y, double width, XFont font, XBrush? color = null)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _graphics.DrawString(value, font, color ?? XBrushes.Black,
                    new XRect(x, y, width, 13), XStringFormats.TopLeft);
            }
        }

        private void Right(string value, double x, double y, double width, XFont font)
        {
            _graphics.DrawString(value, font, XBrushes.Black,
                new XRect(x, y, width, 13), XStringFormats.TopRight);
        }

        private double Wrapped(
            string? value,
            double x,
            double y,
            double width,
            XFont font,
            double lineHeight = 11,
            XBrush? color = null)
        {
            foreach (var line in Wrap(value, width, font))
            {
                Text(line, x, y, width, font, color);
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
                var current = "";
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var next = current.Length == 0 ? word : $"{current} {word}";
                    if (current.Length > 0 && _graphics.MeasureString(next, font).Width > width)
                    {
                        lines.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = next;
                    }
                }
                lines.Add(current);
            }
            return lines;
        }

        private string Money(decimal amount) => $"{_order.Currency} {amount:N2}";

        private static string Date(DateOnly value) => value.ToString("dd/MMM/yyyy", CultureInfo.InvariantCulture);
    }

    public sealed class PurchaseOrderFontResolver : IFontResolver
    {
        private readonly byte[] _regular;
        private readonly byte[] _bold;

        public PurchaseOrderFontResolver()
        {
            _regular = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "Vera.ttf"));
            _bold = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "VeraBd.ttf"));
        }

        public byte[]? GetFont(string faceName) => faceName switch
        {
            "PurchaseOrderVera" => _regular,
            "PurchaseOrderVeraBold" => _bold,
            _ => null
        };

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            return new FontResolverInfo(isBold ? "PurchaseOrderVeraBold" : "PurchaseOrderVera");
        }
    }
}
