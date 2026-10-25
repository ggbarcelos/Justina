using System.Text.Json;
using Justina.Api.Infrastructure.Http;

namespace Justina.Api.Features.Access;

public sealed record InternalPasswordRecoveryRequest(string? Email);
public sealed record InternalPasswordResetRequest(string? Email, string? Token, string? NewPassword);

public sealed class InternalPasswordRecoveryEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.GetPublicRequestContext().Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        InternalPasswordRecoveryRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<InternalPasswordRecoveryRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = ["A valid email address is required."]
            });
        }

        var handler = context.RequestServices.GetRequiredService<InternalPasswordRecoveryHandler>();
        return await handler.ExecuteAsync(context, request, cancellationToken).ConfigureAwait(false);
    }

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}

public sealed class InternalPasswordResetEndpoint
{
    public static async Task<IResult> ExecuteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.GetPublicRequestContext().Audience != PublicAudience.Internal)
        {
            return Results.Unauthorized();
        }

        InternalPasswordResetRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<InternalPasswordResetRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return InvalidRequest();
        }
        catch (InvalidOperationException)
        {
            return InvalidRequest();
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Email)
            || request.Email.Length > 320
            || string.IsNullOrWhiteSpace(request.Token)
            || request.Token.Length > 4096
            || string.IsNullOrWhiteSpace(request.NewPassword)
            || request.NewPassword.Length > 256)
        {
            return InvalidReset();
        }

        var handler = context.RequestServices.GetRequiredService<InternalPasswordResetHandler>();
        return await handler.ExecuteAsync(context, request, cancellationToken).ConfigureAwait(false);
    }

    internal static IResult InvalidReset() => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Password reset is invalid or expired.");

    private static IResult InvalidRequest() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["body"] = ["A valid JSON request body is required."]
    });
}
