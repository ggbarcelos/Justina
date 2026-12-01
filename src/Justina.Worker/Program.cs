using Justina.Worker;
using Justina.Api.Features.Access;
using Justina.Api.Features.Documents;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Leads;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Justina");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("ConnectionStrings:Justina must be configured for the identity message worker.");
}

builder.Services.AddDbContext<JustinaDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddJustinaIdentity(builder.Configuration);
builder.Services.AddAuthentication();
builder.Services.AddJustinaAdministration();
builder.Services.AddResourceAuthorization();
builder.Services.AddScoped<IAssignmentAuthorizationPolicy, IdentityAssignmentAuthorizationPolicy>();
builder.Services.AddScoped<Justina.Api.Infrastructure.Security.IResourceAccessPolicy, LeadAttendanceResourceAccessPolicy>();
builder.Services.AddIdentityMailDelivery(builder.Configuration, builder.Environment);
builder.Services.AddDocumentFeature(builder.Configuration);
builder.Services.AddMinutesFeature();
builder.Services.AddPreContractsFeature();
builder.Services.AddNotificationMessaging();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<Justina.Api.Features.ContractExtraction.OpenRouterContractClient>();
builder.Services.AddHttpClient<Justina.Api.Features.ContractExtraction.BacenRateClient>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<ContractOcrWorker>();
builder.Services.AddHostedService<NotificationDeliveryWorker>();

var host = builder.Build();
host.Run();
