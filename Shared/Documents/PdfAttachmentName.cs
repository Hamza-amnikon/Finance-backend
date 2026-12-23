using System.Text.RegularExpressions;

namespace SparkFinance.Documents
{
    public static class PdfAttachmentName
    {
        public static string Create(string documentType, string documentNumber)
        {
            return SafePart(documentType) + "-" + SafePart(documentNumber) + ".pdf";
        }

        private static string SafePart(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            var sanitized = string.Concat(value.Trim().Select(character =>
                char.IsControl(character) || "<>:\"/\\|?*".Contains(character)
                    ? '-'
                    : character));
            sanitized = Regex.Replace(sanitized, @"\s+", "-").Trim('.', '-', ' ');
            if (sanitized.Length == 0)
            {
                throw new ArgumentException("A PDF attachment requires a document type and number.");
            }

            return sanitized;
        }
    }
}
