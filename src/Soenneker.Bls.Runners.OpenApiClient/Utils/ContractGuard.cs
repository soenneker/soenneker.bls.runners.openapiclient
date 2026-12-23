using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Soenneker.Bls.Runners.OpenApiClient.Utils;

internal static class ContractGuard
{
    internal static void Validate(JsonObject spec, JsonObject? previous)
    {
        if (spec["openapi"]?.ToString().StartsWith("3.", StringComparison.Ordinal) != true ||
            spec["servers"]?[0]?["url"]?.ToString().TrimEnd('/') != "https://api.bls.gov/publicAPI/v2" ||
            spec["paths"] is not JsonObject {Count: > 0} paths || spec["components"]?["schemas"] is not JsonObject {Count: > 0})
            throw new InvalidDataException("Invalid Bls reference.");
        foreach (var (path, item) in paths)
        {
            if (!path.StartsWith('/') || !item!.AsObject().Any(pair => pair.Value?["responses"] is JsonObject {Count: > 0}))
                throw new InvalidDataException($"Missing operation at {path}.");
        }
        Check(spec, previous, "#");
    }

    private static void Check(JsonNode? node, JsonNode? old, string path)
    {
        if (node is JsonObject obj)
        {
            if (obj["$ref"] is JsonValue reference && !reference.ToString().StartsWith("#/", StringComparison.Ordinal))
                throw new InvalidDataException($"External reference at {path}.");

            if (old is JsonObject baseline)
            {
                foreach (var (key, value) in baseline)
                {
                    if (key is "description" or "example" or "examples" or "summary" or "tags" or "info" && path != "#/paths" && !path.EndsWith("/properties", StringComparison.Ordinal))
                        continue;
                    if (!obj.ContainsKey(key) || (key is "type" or "$ref" or "format" && value is JsonValue && !JsonNode.DeepEquals(value, obj[key])))
                        throw new InvalidDataException($"Review contract change at {path}/{key}.");
                }
            }
            foreach (var (key, value) in obj)
                Check(value, (old as JsonObject)?[key], $"{path}/{key}");
        }
        else if (node is JsonArray array)
        {
            if (path.EndsWith("/parameters", StringComparison.Ordinal))
            {
                JsonArray prior = old as JsonArray ?? [];
                static string Id(JsonNode? p) => $"{p?["in"]}:{p?["name"]}:{p?["$ref"]}";
                if (prior.Any(p => !array.Any(a => Id(a) == Id(p))))
                    throw new InvalidDataException($"Removed parameter at {path}.");
                foreach (var p in array)
                {
                    var before = prior.FirstOrDefault(a => Id(a) == Id(p));
                    if (p?["required"]?.ToString() == "true" && before?["required"]?.ToString() != "true" && old != null)
                        throw new InvalidDataException($"New mandatory parameter at {path}.");
                    Check(p, before, path + "/" + Id(p));
                }
            }
            else
                foreach (var child in array)
                    Check(child, null, path);
        }
        else if (old is JsonObject or JsonArray)
            throw new InvalidDataException($"Invalid replacement at {path}.");
    }
}
