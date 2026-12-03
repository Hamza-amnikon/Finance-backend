namespace SalesInvoiceService.API.Services
{
    public sealed class InvoicePdfPaymentSummary
    {
        public decimal PaymentAmount { get; set; }

        public decimal PaidAmount { get; set; }

        public decimal BalanceDue { get; set; }
    }
}
