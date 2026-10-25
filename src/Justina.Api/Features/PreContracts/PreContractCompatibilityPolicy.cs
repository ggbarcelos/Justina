namespace Justina.Api.Features.PreContracts;

/// <summary>Business approval gate for a service/type pair. Production defaults to no approved pairs.</summary>
public interface IPreContractCompatibilityPolicy
{
    ValueTask<bool> IsApprovedAsync(string serviceKey, string typeKey, CancellationToken cancellationToken);
}

public sealed class FailClosedPreContractCompatibilityPolicy : IPreContractCompatibilityPolicy
{
    public ValueTask<bool> IsApprovedAsync(
        string serviceKey,
        string typeKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(false);
    }
}
