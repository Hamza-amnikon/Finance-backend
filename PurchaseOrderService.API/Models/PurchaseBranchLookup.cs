namespace PurchaseOrderService.API.Models
{
    public class PurchaseBranchLookup
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string Address { get; set; } = "";
        public string CompanyRegistrationNumber { get; set; } = "";
        public string TaxRegistrationNumber { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public int? AccountingCompanyId { get; set; }
        public string CountryCode { get; set; } = "";
        public bool IsActive { get; set; }
    }
}
