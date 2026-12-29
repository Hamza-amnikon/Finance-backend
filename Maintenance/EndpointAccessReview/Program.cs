using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Inventory only: parse local source without loading application services or databases.
var root = Directory.GetCurrentDirectory();
var endpoints = new List<object>();
foreach (var project in Directory.GetDirectories(root).Where(path =>
    path.EndsWith(".API", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path) == "AzureADService"))
{
    var controllers = Path.Combine(project, "Controllers");
    var files = Directory.Exists(controllers)
        ? Directory.GetFiles(controllers, "*.cs", SearchOption.AllDirectories).ToList()
        : [];
    files.AddRange(Directory.GetFiles(project, "*Controller.cs", SearchOption.TopDirectoryOnly));
    foreach (var file in files.Distinct())
    {
        var tree = CSharpSyntaxTree.ParseText(await File.ReadAllTextAsync(file));
        foreach (var controller in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            var classAttributes = controller.AttributeLists.SelectMany(list => list.Attributes).ToArray();
            var routes = classAttributes.Where(attribute => attribute.Name.ToString() == "Route")
                .Select(attribute => attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression
                    is LiteralExpressionSyntax value ? value.Token.ValueText : "[dynamic]").ToArray();
            if (routes.Length == 0)
            {
                continue;
            }
            var methods = controller.Members.OfType<MethodDeclarationSyntax>().ToArray();
            foreach (var method in methods)
            {
                var attributes = method.AttributeLists.SelectMany(list => list.Attributes).ToArray();
                foreach (var verb in attributes.Where(attribute => attribute.Name.ToString().StartsWith("Http", StringComparison.Ordinal)))
                {
                    var visited = new HashSet<MethodDeclarationSyntax>();
                    void Visit(MethodDeclarationSyntax current)
                    {
                        if (!visited.Add(current))
                        {
                            return;
                        }
                        var calls = current.DescendantNodes().OfType<InvocationExpressionSyntax>()
                            .Select(call => call.Expression is IdentifierNameSyntax name ? name.Identifier.ValueText : "")
                            .ToHashSet();
                        foreach (var helper in methods.Where(candidate => calls.Contains(candidate.Identifier.ValueText)))
                        {
                            Visit(helper);
                        }
                    }
                    Visit(method);
                    var bodies = string.Join("\n", visited.Select(item => item.ToString()));
                    var compact = Regex.Replace(bodies, @"\s+", "");
                    var guards = classAttributes.Concat(attributes).Where(attribute =>
                        attribute.Name.ToString() is "Authorize" or "ServiceFilter" or "TypeFilter" or "CompanyRead" or "FinanceBranchRead" or "AllowAnonymous")
                        .Select(attribute => attribute.ToString()).ToList();
                    if (bodies.Contains("GetReadScopeAsync(") || bodies.Contains("GetCompanyLookupScopeAsync("))
                    {
                        guards.Add("read scope helper");
                    }
                    if (compact.Contains("GetAsync(Request,") || compact.Contains("GetAsync(http.Request,") ||
                        compact.Contains("GetAsync(request,") || compact.Contains("DenyActionAsync("))
                    {
                        guards.Add("explicit access lookup");
                    }
                    var suffix = verb.ArgumentList?.Arguments.FirstOrDefault()?.Expression
                        is LiteralExpressionSyntax template ? template.Token.ValueText : "";
                    foreach (var route in routes)
                    {
                        var combined = (suffix.StartsWith('/') ? suffix : route.TrimEnd('/') + "/" + suffix).TrimEnd('/');
                        endpoints.Add(new
                        {
                            Service = Path.GetFileName(project),
                            Controller = controller.Identifier.ValueText,
                            Method = method.Identifier.ValueText,
                            Verb = verb.Name.ToString()[4..].ToUpperInvariant(),
                            Route = "/" + combined.TrimStart('/'),
                            File = Path.GetRelativePath(root, file).Replace('\\', '/'),
                            Line = tree.GetLineSpan(method.Span).StartLinePosition.Line + 1,
                            GuardEvidence = guards,
                            Attributes = classAttributes.Concat(attributes).Select(attribute => attribute.ToString()).ToArray(),
                            ProviderConditional = bodies.Contains("Database:Provider") || bodies.Contains("IsFinanceMySql()"),
                            Note = "Guard evidence is a source-review lead, not proof that scope is enforced."
                        });
                    }
                }
            }
        }
    }
}
Directory.CreateDirectory("tmp/code-review");
await File.WriteAllTextAsync("tmp/code-review/backend-endpoint-inventory.json",
    JsonSerializer.Serialize(endpoints, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Inventoried {endpoints.Count} controller verb/route combinations; no application code executed.");
