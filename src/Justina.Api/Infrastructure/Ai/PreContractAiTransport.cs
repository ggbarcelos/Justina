namespace Justina.Api.Infrastructure.Ai;

public sealed record PreContractAiField(string Name, string Value);

/// <summary>
/// Contains only confirmed inputs and an opaque approved-template reference. Implementations must not log payload values.
/// </summary>
public sealed record PreContractAiRequest(
    Guid OperationId,
    Guid AttendanceId,
    Guid MinuteVersionId,
    int MinuteVersionNumber,
    string ServiceKey,
    string TypeKey,
    string TemplateContentReference,
    IReadOnlyList<PreContractAiField> Fields);

/// <summary>An opaque reference to generated output; generated legal content is not copied into application logs.</summary>
public sealed record PreContractAiResponse(string GeneratedContentReference);

/// <summary>Replaceable boundary for pre-contract generation. The default implementation is disabled.</summary>
public interface IPreContractAiTransport
{
    Task<PreContractAiResponse> GenerateAsync(PreContractAiRequest request, CancellationToken cancellationToken);
}

public sealed class UnavailablePreContractAiTransport : IPreContractAiTransport
{
    public Task<PreContractAiResponse> GenerateAsync(
        PreContractAiRequest request,
        CancellationToken cancellationToken) =>
        Task.FromException<PreContractAiResponse>(
            new InvalidOperationException("Pre-contract AI transport is not configured."));
}
