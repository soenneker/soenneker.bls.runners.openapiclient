using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Linq;
using static Soenneker.Bls.Runners.OpenApiClient.Utils.OpenApi;


namespace Soenneker.Bls.Runners.OpenApiClient.Utils;

internal sealed class ReferenceSource(ILogger<ReferenceSource> logger, IConfiguration configuration)
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        DefaultRequestHeaders =
        {
            { "Accept", "application/json, text/html, */*" }
        },
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 32 * 1024 * 1024
    };

    internal async Task<JsonObject> Load(CancellationToken token)
    {
        var root = new Uri(configuration["Bls:ClientGenerationUrl"] ?? "https://api.bls.gov/publicAPI/v2/");
        async Task<JsonObject> Read(string suffix) => JsonNode.Parse(await Get(new Uri(root, suffix), token))!.AsObject();
        var surveys = await Read("surveys");
        var popular = await Read("timeseries/popular");
        string id = popular["Results"]?["series"]?[0]?["seriesID"]?.ToString() ?? throw new InvalidDataException("Missing popular BLS series.");
        if (!id.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("Invalid BLS series identifier.");
        var data = await Read("timeseries/data/" + id + "?latest=true");
        return Build(surveys, popular, data);
    }

    internal static JsonObject Build(JsonObject surveys, JsonObject popular, JsonObject data)
    {
        var schemas = new JsonObject();
        var paths = new JsonObject();
        static JsonArray Records(JsonObject envelope, string key)
        {
            if (envelope["status"]?.ToString() != "REQUEST_SUCCEEDED" || envelope["Results"]?[key] is not JsonArray { Count: > 0 } records)
                throw new InvalidDataException("Incomplete BLS response for " + key);
            return records;
        }

        static JsonObject Properties(JsonArray samples)
        {
            var fields = new JsonObject();
            foreach (var row in samples)
                foreach (var (name, value) in row!.AsObject())
                    if (value is JsonValue scalar)
                        fields[name] = Type(scalar.GetValueKind() switch
                        {
                            System.Text.Json.JsonValueKind.Number => "number",
                            System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => "boolean",
                            _ => "string"
                        });
            return fields;
        }

        JsonObject survey = Properties(Records(surveys, "survey"));
        foreach (string name in new[] { "allowsNetChange", "allowsPercentChange", "hasAnnualAverages" })
            survey[name] = Type("string");
        schemas["Survey"] = Model(survey);
        var series = Properties(Records(popular, "series"));
        if (Records(data, "series")[0]?["data"] is not JsonArray { Count: > 0 } observations)
            throw new InvalidDataException("BLS returned no observations.");
        var point = Properties(observations);
        point["latest"] = Type("string");
        point["footnotes"] = ArrayOf(Model(new() { ["code"] = Type("string"), ["text"] = Type("string") }));
        point["aspects"] = ArrayOf(Model(new() { ["name"] = Type("string"), ["value"] = Type("string") }));
        point["calculations"] = Model(new() { ["net_changes"] = Type("object"), ["pct_changes"] = Type("object") });
        schemas["Observation"] = Model(point);
        series["data"] = ArrayOf(Ref("Observation"));
        series["catalog"] = Type("object");
        schemas["Series"] = Model(series);
        foreach (string model in new[] { "Series", "Survey" })
            schemas[model + "Response"] = Model(new()
            {
                ["status"] = Type("string"), ["responseTime"] = Type("integer"), ["message"] = ArrayOf(Type("string")),
                ["Results"] = Model(new() { [model.ToLowerInvariant()] = ArrayOf(Ref(model)) })
            });

        var options = new JsonObject { ["seriesid"] = ArrayOf(Type("string")), ["startyear"] = Type("string"), ["endyear"] = Type("string"),
            ["registrationkey"] = Type("string"), ["catalog"] = Type("boolean"), ["calculations"] = Type("boolean"),
            ["annualaverage"] = Type("boolean"), ["aspects"] = Type("boolean") };
        schemas["SeriesRequest"] = Model(options);
        schemas["SeriesRequest"]!["required"] = new JsonArray("seriesid");
        var parameters = new JsonArray(Parameter("seriesId", "path", Type("string")), Parameter("latest", "query", Type("boolean")));
        foreach (var (key, value) in options)
            if (key != "seriesid")
                parameters.Add((JsonNode)Parameter(key, "query", value!.DeepClone().AsObject()));
        paths["/timeseries/data/{seriesId}"] = new JsonObject { ["get"] = Operation("ReadSeries", Ref("SeriesResponse"), parameters) };
        paths["/timeseries/data/"] = new JsonObject { ["post"] = Operation("QuerySeries", Ref("SeriesResponse"), [], Ref("SeriesRequest")) };
        paths["/timeseries/popular"] = new JsonObject { ["get"] = Operation("PopularSeries", Ref("SeriesResponse"), new JsonArray(Parameter("survey","query",Type("string")))) };
        paths["/surveys"] = new JsonObject { ["get"] = Operation("ListSurveys", Ref("SurveyResponse"), []) };
        paths["/surveys/{survey}"] = new JsonObject { ["get"] = Operation("ReadSurvey", Ref("SurveyResponse"), new JsonArray(Parameter("survey", "path", Type("string")))) };
        return Document(paths, schemas);
    }

    private async Task<string> Get(Uri uri, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Pow(2, attempt) + Random.Shared.NextDouble());
            try
            {
                using HttpResponseMessage response = await Client.GetAsync(uri, token);
                if (response.Headers.RetryAfter is { } retry)
                    delay = retry.Delta ?? retry.Date - DateTimeOffset.UtcNow ?? delay;
                response.EnsureSuccessStatusCode();
                string text = await response.Content.ReadAsStringAsync(token);
                if (string.IsNullOrWhiteSpace(text))
                    throw new InvalidDataException($"Incomplete documentation at {uri}.");
                return text;
            }
            catch (Exception e) when (attempt < 4 && !token.IsCancellationRequested && e is
                (HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError }
                or TaskCanceledException or InvalidDataException))
            {
                if (delay > TimeSpan.FromMinutes(2))
                    throw;
                logger.LogWarning(e, "Retrying {Page} after attempt {Attempt}", uri, attempt);
                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1), token);
            }
        }
    }
}








