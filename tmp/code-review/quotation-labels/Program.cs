using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
var root = Directory.GetCurrentDirectory();
string Rename(string text)
{
    foreach (var pair in new[] { ("ESTIMATES", "QUOTATIONS"), ("ESTIMATE", "QUOTATION"), ("Estimates", "Quotations"), ("Estimate", "Quotation"), ("estimates", "quotations"), ("estimate", "quotation") })
        text = Regex.Replace(text, @"\b" + pair.Item1 + @"\b", pair.Item2);
    return text;
}
foreach (var directory in Directory.GetDirectories(root, "*.API"))
foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
{
    if (file.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin" or "Migrations")) continue;
    var source = File.ReadAllText(file);
    var tree = CSharpSyntaxTree.ParseText(source);
    var edits = new List<(int Start, int Length, string Text)>();
    foreach (var token in tree.GetRoot().DescendantTokens())
    {
        if (!token.IsKind(SyntaxKind.StringLiteralToken) && !token.IsKind(SyntaxKind.InterpolatedStringTextToken)) continue;
        var value = token.ValueText;
        if (value.StartsWith("/") || value.StartsWith("http") || value.StartsWith("estimates") || value == "Estimate" || value == "SalesEstimate" || value.Contains("sales-estimates") || value.Contains("SalesEstimateService") || value.Contains("SourceEstimate") || value.Contains("SELECT ") || value.Contains("INSERT ") || value.Contains("UPDATE ") || value.Contains("FROM ")) continue;
        // Keep infrastructure names, route segments and stored discriminator values stable.
        if (token.Parent?.Ancestors().OfType<AttributeSyntax>().Any() == true) continue;
        var next = Rename(token.Text);
        if(next != token.Text) edits.Add((token.SpanStart, token.Span.Length, next));
    }
    foreach(var edit in edits.OrderByDescending(edit=>edit.Start)) source=source.Remove(edit.Start,edit.Length).Insert(edit.Start,edit.Text);
    if(edits.Count>0){File.WriteAllText(file,source);Console.WriteLine(Path.GetRelativePath(root,file)+": "+edits.Count);}
}
