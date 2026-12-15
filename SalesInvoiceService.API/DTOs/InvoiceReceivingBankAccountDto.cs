using System.Text.Json.Serialization;

namespace SalesInvoiceService.API.DTOs
{
    public class InvoiceReceivingBankAccountDto
    {
        public int Id { get; set; }

        [JsonIgnore]
        public int? AccountingAccountId { get; set; }

        public string Name { get; set; } = "";

        public string BankName { get; set; } = "";

        [JsonIgnore]
        public string AccountNumber { get; set; } = "";

        public string LastFour { get; set; } = "";

        public string Currency { get; set; } = "";

        public int CurrencyDecimalPlaces { get; set; }
    }
}
