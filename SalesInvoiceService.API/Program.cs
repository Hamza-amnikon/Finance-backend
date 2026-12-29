using SparkFinance.Database;
using SparkFinance.Http;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Repositories;
using SalesInvoiceService.API.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<FinanceCompanyAccess>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false
});

builder.Services.AddControllers();
builder.Services.AddScoped<SalesCreditAccessFilter>();
builder.Services.AddScoped<OrganizationProfilesAccessFilter>();
builder.Services.AddScoped<InvoiceTaxSettingsService>();
builder.Services.AddScoped<ReceivedPaymentVoidService>();
builder.Services.AddScoped<InvoiceEmailService>();
builder.Services.AddOpenApi();

var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "DefaultConnection is missing from appsettings.json.");

builder.Services.AddDbContext<SalesInvoiceDbContext>(options =>
    options.UseFinanceDatabase(
        builder.Configuration,
        connectionString,
        sqlOptions =>
            sqlOptions.MigrationsHistoryTable(
                "__EFMigrationsHistory",
                "sales")));

builder.Services.AddScoped<
    IBranchRepository,
    BranchRepository>();

builder.Services.AddScoped<
    IBranchService,
    BranchService>();

builder.Services.AddScoped<
    ISalesInvoiceCalculator,
    SalesInvoiceCalculator>();

builder.Services.AddScoped<
    ICurrencyRepository,
    CurrencyRepository>();

builder.Services.AddScoped<
    ICurrencyService,
    CurrencyService>();

builder.Services.AddScoped<
    IPaymentModeRepository,
    PaymentModeRepository>();

builder.Services.AddScoped<
    IPaymentModeService,
    PaymentModeService>();

builder.Services.AddScoped<
    IPaymentTermRepository,
    PaymentTermRepository>();

builder.Services.AddScoped<
    IPaymentTermService,
    PaymentTermService>();

builder.Services.AddScoped<
    ISalesInvoiceRepository,
    SalesInvoiceRepository>();

builder.Services.AddScoped<
    ISalesInvoiceService,
    global::SalesInvoiceService.API.Services.SalesInvoiceService>();

builder.Services.AddScoped<
    ISalesInvoicePaymentRepository,
    SalesInvoicePaymentRepository>();

builder.Services.AddScoped<
    ISalesInvoicePaymentService,
    SalesInvoicePaymentService>();

// Credit notes
builder.Services.AddScoped<
    ISalesCreditNoteCalculator,
    SalesCreditNoteCalculator>();

builder.Services.AddScoped<
    ISalesCreditNoteRepository,
    SalesCreditNoteRepository>();

builder.Services.AddScoped<
    ISalesCreditNoteService,
    SalesCreditNoteService>();

builder.Services.AddScoped<
    ICustomerCreditService,
    CustomerCreditService>();

builder.Services.AddScoped<
    ICustomerStatementService,
    CustomerStatementService>();

builder.Services.AddHttpClient<
    IClientApiService,
    ClientApiService>(httpClient =>
    {
        var baseUrl = builder.Configuration[
            "Services:ClientService:BaseUrl"]
            ?? throw new InvalidOperationException(
                "ClientService BaseUrl is missing from appsettings.json.");

        httpClient.BaseAddress = new Uri(baseUrl);
        httpClient.Timeout = TimeSpan.FromSeconds(15);
    });

builder.Services.AddScoped<
    IInvoiceEstimateConversionService,
    InvoiceEstimateConversionService>();

builder.Services.AddHttpClient<
    IEstimateApiService,
    EstimateApiService>(httpClient =>
    {
        var baseUrl = builder.Configuration[
            "Services:SalesEstimateService:BaseUrl"]
            ?? throw new InvalidOperationException(
                "SalesEstimateService BaseUrl is missing from appsettings.json.");

        httpClient.BaseAddress = new Uri(baseUrl);
        httpClient.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false
    });

builder.Services.AddTransient<FinanceInternalServiceHandler>();
builder.Services.AddHttpClient<
    IAccountingApiService,
    AccountingApiService>(httpClient =>
    {
        var baseUrl = builder.Configuration[
            "Services:AccountingService:BaseUrl"]
            ?? throw new InvalidOperationException(
                "AccountingService BaseUrl is missing from appsettings.json.");

        httpClient.BaseAddress = new Uri(baseUrl);
        httpClient.Timeout = TimeSpan.FromSeconds(15);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false
    })
.AddHttpMessageHandler<FinanceInternalServiceHandler>();

builder.Services.AddHttpClient<
    IInvoiceExchangeRateService,
    InvoiceExchangeRateService>(httpClient =>
    {
        var baseUrl = builder.Configuration[
            "Services:ExchangeRateService:BaseUrl"]
            ?? throw new InvalidOperationException(
                "ExchangeRateService BaseUrl is missing from appsettings.json.");

        httpClient.BaseAddress = new Uri(baseUrl);
        httpClient.Timeout = TimeSpan.FromSeconds(15);
    });

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint(
            "/openapi/v1.json",
            "Sales Invoice API v1");
    });
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.UseFinanceRequestCancellation();

app.MapControllers();

app.Run();
