using AccountingService.API.Controllers;
using AccountingService.API.Data;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Calculation fixtures use a test-only verified admin, rather than anonymous production access.
internal sealed class ReportTestHost(WebApplication app, HttpClient client) : IAsyncDisposable
{
    public HttpClient Client { get; } = client;

    public static async Task<ReportTestHost> StartAsync(string connection)
    {
        var database = new SqlConnectionStringBuilder(connection).InitialCatalog;
        var prefix = database.StartsWith("OrbitAgingTests_", StringComparison.Ordinal)
            ? "OrbitAgingTests_"
            : "OrbitReconTests_";
        if (!database.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(database[prefix.Length..], "N", out _))
        {
            throw new InvalidOperationException("Report test hosts require a disposable fixture database.");
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<AccountingDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddSingleton<IAccountingPageAccess, FixtureReportAccess>();
        builder.Services.AddScoped<IReconciliationReportService, ReconciliationReportService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(AgingReportsController).Assembly);
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        return new ReportTestHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    private sealed class FixtureReportAccess : IAccountingPageAccess
    {
        public Task<LedgerAccess> GetAsync(HttpRequest request, string? permissionCode, CancellationToken cancellationToken)
        {
            return Task.FromResult(new LedgerAccess(200, true, []));
        }
    }
}
