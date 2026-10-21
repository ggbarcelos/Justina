using System.Text.Json;

namespace Justina.Api.Infrastructure.Http;

public static class ApiDefaults
{
    public const string ApiV1Prefix = "/api/v1";

    public static IServiceCollection AddApiDefaults(this IServiceCollection services)
    {
        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                if (context.ProblemDetails.Status >= StatusCodes.Status500InternalServerError)
                {
                    context.ProblemDetails.Title = "An unexpected error occurred.";
                    context.ProblemDetails.Detail = null;
                }
            };
        });

        services.AddValidation();
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.PropertyNameCaseInsensitive = true;
        });

        services.AddOpenApi("v1", options =>
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Justina API";
                document.Info.Version = "v1";
                return Task.CompletedTask;
            }));

        return services;
    }

    public static IApplicationBuilder UseApiDefaults(this IApplicationBuilder app)
    {
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(static state =>
            {
                var response = ((HttpContext)state).Response;
                response.Headers["Cache-Control"] = "no-store";
                return Task.CompletedTask;
            }, context);

            await next();
        });

        app.UseExceptionHandler();
        app.UseStatusCodePages();

        return app;
    }
}
