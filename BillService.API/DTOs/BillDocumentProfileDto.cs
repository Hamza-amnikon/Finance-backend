namespace BillService.API.DTOs
{
    public class BillDocumentProfileDto
    {
        public string CompanyName { get; set; } = "";
        public string Address { get; set; } = "";
        public string CompanyRegistrationNumber { get; set; } = "";
        public string TaxRegistrationNumber { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public string CountryCode { get; set; } = "";
    }
}
