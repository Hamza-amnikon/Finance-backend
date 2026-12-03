using PdfSharp.Fonts;

namespace SalesInvoiceService.API.Services
{
    public sealed class InvoicePdfFontResolver : IFontResolver
    {
        private readonly byte[] _fontBytes;
        private readonly byte[] _boldFontBytes;

        public InvoicePdfFontResolver(IWebHostEnvironment environment)
        {
            _fontBytes = File.ReadAllBytes(
                Path.Combine(environment.ContentRootPath, "Fonts", "Vera.ttf"));
            _boldFontBytes = File.ReadAllBytes(
                Path.Combine(environment.ContentRootPath, "Fonts", "VeraBd.ttf"));
        }

        public byte[]? GetFont(string faceName)
        {
            return faceName switch
            {
                "InvoiceVera" => _fontBytes,
                "InvoiceVeraBold" => _boldFontBytes,
                _ => null
            };
        }

        public FontResolverInfo? ResolveTypeface(
            string familyName,
            bool isBold,
            bool isItalic)
        {
            return new FontResolverInfo(isBold ? "InvoiceVeraBold" : "InvoiceVera");
        }
    }
}
