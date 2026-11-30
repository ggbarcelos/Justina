using Justina.Api.Features.OpenRouter;
using Justina.Api.Infrastructure.OpenRouter;
using Justina.Api.Infrastructure.Microsoft365;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Justina.Api.Features.Access;
using Justina.Api.Features.Documents;
using Justina.Api.Features.Meetings;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.OfflineSummaries;

var migrationMode = args.Length == 1 && string.Equals(args[0], "--migrate", StringComparison.Ordinal);
var bootstrapMode = args.Length == 1 && string.Equals(args[0], "--bootstrap-admin", StringComparison.Ordinal);
var resendBootstrapMode = args.Length == 1 && string.Equals(args[0], "--resend-bootstrap-admin", StringComparison.Ordinal);
var builder = WebApplication.CreateBuilder(migrationMode || bootstrapMode || resendBootstrapMode ? [] : args);
var connectionString = builder.Configuration.GetConnectionString("Justina");

if ((migrationMode || bootstrapMode || resendBootstrapMode) && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("ConnectionStrings:Justina must be configured for this one-shot job.");
}

if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContext<JustinaDbContext>(options => options.UseNpgsql(connectionString));

    if (!migrationMode)
    {
        builder.Services.AddJustinaIdentity(builder.Configuration);
        builder.Services.AddJustinaAdministration();
        builder.Services.AddScoped<IResourceAccessPolicy, SchedulingAccessPolicy>();
    }
}

if (bootstrapMode || resendBootstrapMode)
{
    builder.Services.AddScoped<BootstrapAdminJob>();
}

builder.Services.AddApiDefaults();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient<OpenRouterCreditsClient>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("OpenRouterInference", client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<OpenRouterAdministration>();
builder.Services.AddJustinaAccessSecurity();
builder.Services.AddResourceAuthorization();
builder.Services.AddAccessEndpointHandlers();
if (!migrationMode)
{
    builder.Services.AddLeadFeature();
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<LeadCrmRealtimePublisher>();
    builder.Services.AddDocumentFeature(builder.Configuration);
    builder.Services.AddMinutesFeature();
    builder.Services.AddMinutesEndpointHandlers();
    builder.Services.AddPreContractsFeature();
    builder.Services.AddTrustedProxy(builder.Configuration);
}
if (!migrationMode)
{
    builder.Services.AddScoped<GetOfflineSummariesHandler>();
    builder.Services.AddScoped<RecordMeetingOccurrenceHandler>();
}

builder.Services.AddHttpClient<IGraphAccessTokenProvider, SchedulingTokenProvider>();
builder.Services.AddHttpClient<IGraphCalendarAdapter, GraphCalendarAdapter>();

var app = builder.Build();

if (migrationMode)
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
    await dbContext.Database.MigrateAsync();
    return;
}

if (bootstrapMode || resendBootstrapMode)
{
    await using var scope = app.Services.CreateAsyncScope();
    var job = scope.ServiceProvider.GetRequiredService<BootstrapAdminJob>();
    await job.ExecuteAsync(builder.Configuration, reissue: resendBootstrapMode, CancellationToken.None);
    return;
}

app.UseApiDefaults();
app.UseTrustedProxy();
app.UseHttpsRedirection();
app.UseRouting();
app.UseClientVersionFilter();
app.UseAuthentication();
app.UseSessionValidation();
app.UseCsrfProtection();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi("/api/openapi/{documentName}.json");
}

app.MapAccessEndpoints();
OpenRouterAdministration.Map(app);
app.MapLeadEndpoints();
app.MapHub<LeadCrmHub>($"{ApiDefaults.ApiV1Prefix}/hubs/lead-crm")
    .RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        context.Resource is HttpContext httpContext
        && httpContext.Features.Get<PublicRequestContext>()?.Audience is PublicAudience.Internal or PublicAudience.Partner));
app.MapDocumentEndpoints();
app.MapSchedulingEndpoints();
app.MapMeetingOccurrenceEndpoints();
app.MapMinutesEndpoints();
app.MapPreContractEndpoints();
app.MapOfflineSummaryEndpoints();

app.Run();

public partial class Program
{
}
