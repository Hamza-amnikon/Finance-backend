namespace SparkFinance.Validation
{
    internal static class ChequeNumberValidation
    {
        public const string ErrorMessage = "Cheque number must contain exactly 6 digits.";

        public static bool IsValid(string? paymentMode, string? reference)
        {
            var mode = paymentMode?.Trim();
            if (!string.Equals(mode, "Cheque", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(mode, "Check", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var number = reference?.Trim();
            return number is { Length: 6 } &&
                number.All(character => character >= '0' && character <= '9');
        }
    }
}
