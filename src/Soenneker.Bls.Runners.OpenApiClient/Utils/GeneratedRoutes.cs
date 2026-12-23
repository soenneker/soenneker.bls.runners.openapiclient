using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Soenneker.Bls.Runners.OpenApiClient.Utils;

internal static partial class GeneratedRoutes
{
    [GeneratedRegex("base\\(requestAdapter, \"\\{\\+baseurl\\}([^\"]*)\"")]
    private static partial Regex Constructor();

    [GeneratedRegex(@"\{[^{}]+\}")]
    private static partial Regex Variable();

    private static string Shape(string path) => Variable().Replace(Uri.UnescapeDataString(path).TrimEnd('/'), "{}");

    internal static void Verify(string directory, JsonObject paths)
    {
        var missing = paths.SelectMany(p => p.Value!.AsObject()
            .Where(op => op.Key is "get" or "post" or "put" or "patch" or "delete")
            .Select(op => op.Key.ToUpperInvariant() + " " + Shape(p.Key))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(directory, "*RequestBuilder.cs", SearchOption.AllDirectories))
        {
            string code = File.ReadAllText(file);
            string template = Constructor().Match(code).Groups[1].Value;
            string path = Shape(template.Split("{?", 2)[0].Split('?', 2)[0]);
            foreach (string method in new[] {"GET","POST","PUT","PATCH","DELETE"})
                if (code.Contains($"new RequestInformation(Method.{method},", StringComparison.Ordinal))
                    missing.Remove(method + " " + path);
        }
        if (missing.Count != 0)
            throw new InvalidDataException($"Missing {missing.Count} operations: {string.Join(", ", missing.Take(5))}");
    }
}
