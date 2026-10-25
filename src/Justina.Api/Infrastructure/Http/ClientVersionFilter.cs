using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Mvc;

namespace Justina.Api.Infrastructure.Http;

/// <summary>Rejects mutating API commands from clients older than the audience's configured minimum.</summary>
public sealed class ClientVersionFilter(RequestDelegate next)
{
    public const string HeaderName = "X-Justina-Client-Version";

    public static string ReadMinimumVersion(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key]) ? "1.0.0" : configuration[key]!.Trim();

    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (!IsCommand(context.Request.Method)
            || !context.Request.Path.StartsWithSegments(ApiDefaults.ApiV1Prefix))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var audience = context.Features.Get<PublicRequestContext>()?.Audience;
        var (minimumVersionKey, minimumVersionField) = audience switch
        {
            PublicAudience.Internal => ("ClientPolicy:MinimumDashboardVersion", "minimumDashboardVersion"),
            PublicAudience.Partner => ("ClientPolicy:MinimumPartnerVersion", "minimumPartnerVersion"),
            _ => (null, null)
        };
        if (minimumVersionKey is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!context.Request.Headers.TryGetValue(HeaderName, out var suppliedValues)
            || suppliedValues.Count != 1)
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "The client version header is required exactly once.",
                    extensions: new Dictionary<string, object?> { ["code"] = "invalid_client_version" })
                .ExecuteAsync(context)
                .ConfigureAwait(false);
            return;
        }

        var minimumVersion = ReadMinimumVersion(configuration, minimumVersionKey);
        if (!Version.TryParse(minimumVersion, out var minimum))
        {
            throw new InvalidOperationException($"The configured minimum client version '{minimumVersionKey}' is invalid.");
        }

        var suppliedVersion = suppliedValues[0]?.Trim();
        if (!Version.TryParse(suppliedVersion, out var clientVersion))
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "The client version is invalid.",
                    extensions: new Dictionary<string, object?> { ["code"] = "invalid_client_version" })
                .ExecuteAsync(context)
                .ConfigureAwait(false);
            return;
        }

        if (clientVersion < minimum)
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status426UpgradeRequired,
                    title: "A newer client version is required.",
                    type: "https://justina.invalid/problems/client-version-too-old",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "client_version_too_old",
                        ["minimumVersion"] = minimum.ToString(3),
                        ["audienceMinimumVersionField"] = minimumVersionField
                    })
                .ExecuteAsync(context)
                .ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static bool IsCommand(string method) =>
        HttpMethods.IsPost(method)
        || HttpMethods.IsPut(method)
        || HttpMethods.IsPatch(method)
        || HttpMethods.IsDelete(method);
}

public static class ClientVersionFilterExtensions
{
    public static IApplicationBuilder UseClientVersionFilter(this IApplicationBuilder app) =>
        app.UseMiddleware<ClientVersionFilter>();
}
