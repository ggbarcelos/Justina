namespace Justina.Api.Infrastructure.Http;

public enum PublicAudience
{
    Internal,
    Partner
}

/// <summary>The public origin selected by the trusted proxy boundary.</summary>
public sealed record PublicRequestContext(PublicAudience Audience, Uri Origin)
{
    public string SessionCookieName => Audience switch
    {
        PublicAudience.Internal => "__Host-Justina.Dashboard",
        PublicAudience.Partner => "__Host-Justina.Partner",
        _ => throw new InvalidOperationException("The public audience is not supported.")
    };
}

public static class PublicRequestContextExtensions
{
    public static PublicRequestContext GetPublicRequestContext(this HttpContext context) =>
        context.Features.Get<PublicRequestContext>()
        ?? throw new InvalidOperationException("The trusted proxy boundary has not selected a public origin.");
}
