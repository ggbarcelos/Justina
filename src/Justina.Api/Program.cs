using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var migrationMode = args.Length == 1 && string.Equals(args[0], "--migrate", StringComparison.Ordinal);
var builder = WebApplication.CreateBuilder(migrationMode ? [] : args);
var connectionString = builder.Configuration.GetConnectionString("Justina");

if (migrationMode && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("ConnectionStrings:Justina must be configured to run database migrations.");
}

if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContext<JustinaDbContext>(options => options.UseNpgsql(connectionString));
}

builder.Services.AddApiDefaults();
if (!migrationMode)
{
    builder.Services.AddTrustedProxy(builder.Configuration);
}

var app = builder.Build();

if (migrationMode)
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
    await dbContext.Database.MigrateAsync();
    return;
}

app.UseApiDefaults();
app.UseTrustedProxy();
app.UseHttpsRedirection();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi("/api/openapi/{documentName}.json");
}

app.Run();

public partial class Program
{
}
