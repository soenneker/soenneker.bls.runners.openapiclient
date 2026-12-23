using System;
using System.Text.Json.Nodes;

namespace Soenneker.Bls.Runners.OpenApiClient.Utils;

internal static class OpenApi
{
    internal static JsonObject Type(string type) => new() { ["type"] = type };
    internal static JsonObject ArrayOf(JsonObject items) => new() { ["type"] = "array", ["items"] = items };
    internal static JsonObject Ref(string name) => new() { ["$ref"] = "#/components/schemas/" + name };
    internal static JsonObject Model(JsonObject properties) => new() { ["type"] = "object", ["properties"] = properties };
    internal static JsonObject Content(JsonObject schema) => new() { ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema } } };
    internal static JsonObject Parameter(string name, string location, JsonObject schema, bool required = false) =>
        new() { ["name"] = name, ["in"] = location, ["required"] = required || location == "path", ["schema"] = schema };
    internal static JsonObject Operation(string id, JsonObject response, JsonArray parameters, JsonObject? request = null)
    {
        var ok = Content(response);
        ok["description"] = "Successful response";
        var op = new JsonObject { ["operationId"] = id, ["parameters"] = parameters, ["responses"] = new JsonObject { ["200"] = ok } };
        if (request != null)
            op["requestBody"] = Content(request);
        return op;
    }

    internal static JsonObject Document(JsonObject paths, JsonObject schemas) => new()
    {
        ["openapi"] = "3.0.3",
        ["info"] = new JsonObject { ["title"] = "Bls API", ["version"] = "2" },
        ["servers"] = new JsonArray(new JsonObject { ["url"] = "https://api.bls.gov/publicAPI/v2" }),
        ["paths"] = paths,
        ["components"] = new JsonObject { ["schemas"] = schemas }
    };
}
