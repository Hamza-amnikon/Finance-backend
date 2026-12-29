using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AzureADService.Configuration;
using AzureADService.Controllers;
using AzureADService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using GraphClientFactory = AzureADService.Services.GraphClientFactory;

if (args.SequenceEqual(new[] { "--live-read-only-check" }))
{
    var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(Directory.GetCurrentDirectory(), "AzureADService"))
        .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
        .AddUserSecrets(typeof(GraphClientFactory).Assembly).AddEnvironmentVariables().Build();
    var settings = configuration.GetSection("Directory").Get<AzureAdSettings>() ?? new AzureAdSettings();
    var lookup = new AzureGraphService(new GraphClientFactory(Options.Create(settings)));
    if (!lookup.IsConfigured)
    {
        throw new InvalidOperationException("Directory credentials are not configured.");
    }
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var matches = await lookup.SearchUsersAsync("mahi", timeout.Token);
    Console.WriteLine($"Live read-only Microsoft Graph prefix search succeeded: {matches.Count} matching accounts, complete email/identity details: {matches.All(row => !string.IsNullOrWhiteSpace(row.Email) && !string.IsNullOrWhiteSpace(row.UserPrincipalName))}. No accounts or permissions changed.");
    return;
}

var tenant = Guid.Parse("11111111-1111-4111-8111-111111111111");
var first = Guid.Parse("22222222-2222-4222-8222-222222222222");
var second = Guid.Parse("33333333-3333-4333-8333-333333333333");
var handler = new GraphRecorder();
using var http = new HttpClient(handler);
var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: http);
var graph = new GraphServiceClient(adapter);
var service = new AzureGraphService(graph, tenant);
var checks = 0;
void Check(bool passed, string description)
{
    if (!passed)
    {
        throw new InvalidOperationException("FAIL: " + description);
    }
    checks++;
    Console.WriteLine("PASS: " + description);
}
handler.Body = JsonSerializer.Serialize(new
{
    value = new object[]
    {
        new { id = first.ToString(), displayName = "Mahi Example", mail = (string?)null, userPrincipalName = "mahi@example.test" },
        new { id = second.ToString(), displayName = "Mahin Example", mail = "alias@example.test", userPrincipalName = "mahin@example.test" },
        new { id = "invalid", displayName = "Invalid identity", mail = "invalid@example.test", userPrincipalName = "invalid@example.test" }
    }
});
var result = await service.SearchUsersAsync("  mahi  ", default);
Check(result.Count == 2 && result.All(user => user.TenantId == tenant), "Partial name search returns only valid identities in the configured tenant");
Check(result[0].Email == "mahi@example.test" && result[1].Email == "alias@example.test", "Email falls back to sign-in address when directory mail is absent");
var parameters = QueryHelpers.ParseQuery(handler.LastUri!.Query);
Check(parameters["$filter"] == "startswith(displayName,'mahi') or startswith(mail,'mahi') or startswith(userPrincipalName,'mahi')", "Search covers display name, email and sign-in prefixes");
Check(parameters["$top"] == "20" && parameters["$count"] == "true" && handler.Consistency == "eventual", "Search is bounded and uses directory consistency headers");
Check(parameters["$select"] == "id,displayName,mail,userPrincipalName", "Only basic identity and contact fields are requested");
await service.SearchUsersAsync("O'Neil", default);
Check(QueryHelpers.ParseQuery(handler.LastUri!.Query)["$filter"].ToString().Contains("'O''Neil'", StringComparison.Ordinal), "Apostrophes remain escaped prefix literals");
foreach (var invalid in new[] { "", "m", "ma\nhi", new string('x', 255) })
{
    var calls = handler.Calls;
    try
    {
        await service.SearchUsersAsync(invalid, default);
        throw new InvalidOperationException("Invalid prefix was accepted.");
    }
    catch (ArgumentException)
    {
        Check(handler.Calls == calls, "Invalid search is rejected before a directory request");
    }
}
var controller = new UsersController(service);
Check(await controller.Search(null, "m", default) is BadRequestObjectResult, "Controller rejects short searches");
Check(await controller.Search(null, "mahi", default) is OkObjectResult, "Controller accepts a partial name");
Check(await new UsersController(new AzureGraphService(null, tenant)).Search(null, "mahi", default) is ObjectResult { StatusCode: 503 }, "Unconfigured directory fails with a useful service error");
handler.Body = JsonSerializer.Serialize(new { id = first, displayName = "Mahi Example", mail = "mahi@example.test", userPrincipalName = "mahi@example.test" });
Check(await controller.Search("mahi@example.test", null, default) is OkObjectResult && Uri.UnescapeDataString(handler.LastUri!.AbsolutePath).Contains("/users/mahi@example.test"), "Exact-email lookup remains compatible");
handler.Status = HttpStatusCode.Forbidden;
handler.Body = "{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"Fixture forbidden\"}}";
Check(await controller.Search(null, "mahi", default) is ObjectResult { StatusCode: 503 }, "Graph permission failures produce a service error rather than granting access");
var authorization = typeof(UsersController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
    .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
Check(authorization.Policy == "ManageDirectoryUsers", "Existing directory management policy remains required");
Console.WriteLine(checks + " directory search checks passed without live accounts or permission changes.");

sealed class GraphRecorder : HttpMessageHandler
{
    public string Body { get; set; } = "{\"value\":[]}";
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public Uri? LastUri { get; private set; }
    public string? Consistency { get; private set; }
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
        {
            throw new InvalidOperationException("Directory diagnostics must be GET only.");
        }
        Calls++;
        LastUri = request.RequestUri;
        Consistency = request.Headers.TryGetValues("ConsistencyLevel", out var values) ? values.Single() : null;
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
    }
}
