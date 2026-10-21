using Justina.AdminCore.ReferenceHost;
using Justina.AdminCore.ReferenceHost.Catalog;
using Justina.AdminCore.ReferenceHost.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents();

var catalogPath = builder.Configuration["ReferenceHost:CatalogPath"];
if (string.IsNullOrWhiteSpace(catalogPath))
{
    catalogPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "reference-catalog.json");
}

builder.Services.AddSingleton<IReferenceCatalogStore>(
    _ => new JsonReferenceCatalogStore(catalogPath));

var app = builder.Build();

app.UseStaticFiles();
app.UseAntiforgery();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/reference/catalog", async (
    IReferenceCatalogStore catalogStore,
    CancellationToken cancellationToken) => Results.Ok(await catalogStore.ReadAsync(cancellationToken)));

app.MapRazorComponents<App>();

app.Run();

public partial class Program
{
}
