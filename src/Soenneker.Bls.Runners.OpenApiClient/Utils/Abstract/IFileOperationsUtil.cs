using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Bls.Runners.OpenApiClient.Utils.Abstract;

/// <summary>Regenerates the Bls client from the official reference.</summary>
public interface IFileOperationsUtil
{
    /// <summary>Validates the reference and builds changed contracts before publishing.</summary>
    ValueTask Process(CancellationToken cancellationToken = default);
}
