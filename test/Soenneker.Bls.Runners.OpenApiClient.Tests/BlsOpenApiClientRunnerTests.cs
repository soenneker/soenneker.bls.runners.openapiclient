using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Soenneker.Bls.Runners.OpenApiClient.Utils;

namespace Soenneker.Bls.Runners.OpenApiClient.Tests;

public sealed class BlsOpenApiClientRunnerTests
{
    [Test]
    public async Task ParsesReferenceAndBlocksContractLoss()
    {
        var sample = JsonNode.Parse("""{"status":"REQUEST_SUCCEEDED","Results":{"series":[{"seriesID":"ABC","data":[{"value":"12"}]}],"survey":[{"survey_name":"Prices"}]}}""")!.AsObject();
        JsonObject spec = ReferenceSource.Build(sample, sample, sample);
        await Assert.That(spec["paths"]!["/timeseries/data/"]!["post"]!["requestBody"]).IsNotNull();
        ContractGuard.Validate(spec, null);
        JsonObject next = spec.DeepClone().AsObject();
        ContractGuard.Validate(next, spec);
        next["paths"] = new JsonObject { ["/other"] = JsonNode.Parse("""{"get":{"responses":{"200":{"description":"OK"}}}}""") };
        await Assert.That(() => ContractGuard.Validate(next, spec)).Throws<InvalidDataException>();
    }
}




