using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Git.Util.Abstract;
using Soenneker.Kiota.Util.Abstract;
using Soenneker.OpenApi.Fixer.Abstract;
using Soenneker.Bls.Runners.OpenApiClient.Utils.Abstract;
using Soenneker.Utils.Dotnet.Abstract;
using Soenneker.Utils.Environment;

namespace Soenneker.Bls.Runners.OpenApiClient.Utils;

internal sealed class FileOperationsUtil(ILogger<FileOperationsUtil> logger, IConfiguration configuration, ReferenceSource source,
    IGitUtil git, IDotnetUtil dotnet, IKiotaUtil kiota, IOpenApiFixer fixer,
    IFileUtil fileUtil, IDirectoryUtil directoryUtil) : IFileOperationsUtil
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, NewLine = "\n" };

    public async ValueTask Process(CancellationToken cancellationToken = default)
    {
        JsonObject candidate = await source.Load(cancellationToken);
        string? local = configuration["Bls:LocalDirectory"];
        bool publish = string.IsNullOrWhiteSpace(local);
        string root = publish
            ? await git.CloneToTempDirectory("https://github.com/soenneker/soenneker.bls.openapiclient", cancellationToken: cancellationToken)
            : Path.GetFullPath(local!);
        string project = Path.Combine(root, "src", Constants.Library);
        string projectFile = Path.Combine(project, Constants.Library + ".csproj");
        if (!await fileUtil.Exists(projectFile, cancellationToken))
            throw new InvalidDataException("Missing Bls client project.");

        string spec = Path.Combine(root, "openapi.json");
        JsonObject? previous = await fileUtil.Exists(spec, cancellationToken) ? JsonNode.Parse(await fileUtil.Read(spec, cancellationToken: cancellationToken))!.AsObject() : null;
        if (publish && previous is null)
            throw new InvalidDataException("Refusing to publish without a baseline OpenAPI document.");


        ContractGuard.Validate(candidate, previous);
        logger.LogInformation("Validated {Count} Bls paths", candidate["paths"]!.AsObject().Count);
        if (JsonNode.DeepEquals(candidate, previous) && await fileUtil.Exists(Path.Combine(project, "BlsOpenApiClient.cs"), cancellationToken) &&
            await fileUtil.Exists(Path.Combine(root, "openapi.fixed.json"), cancellationToken))
        {
            logger.LogInformation("Bls reference is unchanged. Skipping generation.");
            return;
        }

        // Build from an empty source tree. Stale files cannot mask a failed generator.
        string stage = await directoryUtil.CreateTempDirectory(cancellationToken);
        try
        {
            string generated = Path.Combine(stage, "src", Constants.Library);
            await directoryUtil.Create(generated, cancellationToken: cancellationToken);
            string stagedProject = Path.Combine(generated, Constants.Library + ".csproj");
            File.Copy(projectFile, stagedProject);
            string input = Path.Combine(stage, "openapi.json");
            string fixedSpec = Path.Combine(stage, "openapi.fixed.json");
            await fileUtil.Write(input, candidate.ToJsonString(Options) + "\n", cancellationToken: cancellationToken);
            await fixer.Fix(input, fixedSpec, cancellationToken);
            await kiota.Generate(fixedSpec, "BlsOpenApiClient", Constants.Library, stage, cancellationToken);
            await fixer.RepairGeneratedClient(generated, cancellationToken);
            GeneratedRoutes.Verify(generated, candidate["paths"]!.AsObject());
            if (!await fileUtil.Exists(Path.Combine(generated, "BlsOpenApiClient.cs"), cancellationToken))
                throw new InvalidDataException("Kiota did not produce the expected Bls client and models.");

            await dotnet.Restore(stagedProject, cancellationToken: cancellationToken);
            if (!await dotnet.Build(stagedProject, true, "Release", false, cancellationToken: cancellationToken))
                throw new InvalidOperationException("Generated Bls client did not build.");

            cancellationToken.ThrowIfCancellationRequested();
            await CopyGenerated(generated, project, cancellationToken);
            await fileUtil.Copy(fixedSpec, Path.Combine(root, "openapi.fixed.json"), cancellationToken: cancellationToken);
            await fileUtil.Copy(input, spec, cancellationToken: cancellationToken);
            if (publish)
                await git.CommitAndPush(root, "Update Bls client from the OpenAPI reference", EnvironmentUtil.GetVariableStrict("GH__TOKEN"),
                    EnvironmentUtil.GetVariableStrict("GIT__NAME"), EnvironmentUtil.GetVariableStrict("GIT__EMAIL"), cancellationToken);
        }
        finally
        {
            await directoryUtil.Delete(stage);
        }
    }

    private async Task CopyGenerated(string generated, string project, CancellationToken cancellationToken)
    {
        foreach (string file in await directoryUtil.GetFilesByExtension(project, ".cs", recursive: true, cancellationToken: cancellationToken))
        {
            string relative = Path.GetRelativePath(project, file);
            if (!IsBuildOutput(relative) && !await fileUtil.Exists(Path.Combine(generated, relative), cancellationToken) &&
                File.ReadLines(file).Take(3).Any(line => line.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)))
                await fileUtil.Delete(file, cancellationToken: cancellationToken);
        }
        foreach (string file in await directoryUtil.GetFilesByExtension(generated, "", true, cancellationToken))
        {
            string relative = Path.GetRelativePath(generated, file);
            if (IsBuildOutput(relative) || !(file.EndsWith(".cs", StringComparison.Ordinal) || Path.GetFileName(file) == "kiota-lock.json"))
                continue;
            string destination = Path.Combine(project, relative);
            await directoryUtil.Create(Path.GetDirectoryName(destination)!, cancellationToken: cancellationToken);
            await fileUtil.Copy(file, destination, cancellationToken: cancellationToken);
        }
    }

    private static bool IsBuildOutput(string relative) => relative.Split(Path.DirectorySeparatorChar)[0] is "bin" or "obj";
}
