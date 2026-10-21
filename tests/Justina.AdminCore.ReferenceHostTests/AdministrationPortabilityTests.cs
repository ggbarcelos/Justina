using System.Reflection;
using System.Net.Http.Json;
using Justina.AdminCore.ReferenceHost.Catalog;
using Justina.AdminCore.ReferenceHost.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.AdminCore.ReferenceHostTests;

public sealed class AdministrationPortabilityTests
{
    [Fact]
    public async Task Reference_catalog_contract_is_versioned_and_persists_host_owned_keys()
    {
        var root = Path.Combine(Path.GetTempPath(), "justina-reference-host-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "catalog.json");
        var store = new JsonReferenceCatalogStore(path);

        try
        {
            var original = await store.ReadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(1, original.SchemaVersion);
            Assert.Equal("justina-reference", original.HostKey);
            Assert.Contains(original.Modules, module => module.Key == "workspace");
            Assert.Contains(original.Actions, action => action.Key == "manage");

            var edited = original with
            {
                Modules = original.Modules.Append(
                    new ReferenceModule("reports", "Relatórios", [new ReferenceResource("summary", "Resumo", ["view"])]))
                    .ToArray()
            };

            await store.SaveAsync(edited, TestContext.Current.CancellationToken);
            var restored = await new JsonReferenceCatalogStore(path).ReadAsync(TestContext.Current.CancellationToken);

            Assert.Contains(restored.Modules, module => module.Key == "reports");
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Host_exposes_its_catalog_and_renders_the_shared_component()
    {
        var root = Path.Combine(Path.GetTempPath(), "justina-reference-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "catalog.json");

        try
        {
            await using var factory = new WebApplicationFactory<global::Program>()
                .WithWebHostBuilder(builder => builder
                    .UseSetting("ReferenceHost:CatalogPath", path)
                    .ConfigureServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider()));
            using var client = factory.CreateClient();

            var catalog = await client.GetFromJsonAsync<ReferenceCatalog>(
                "/reference/catalog", TestContext.Current.CancellationToken);
            var page = await client.GetStringAsync("/", TestContext.Current.CancellationToken);

            Assert.NotNull(catalog);
            Assert.Equal("justina-reference", catalog.HostKey);
            Assert.Contains("Administração em um host independente", page);
            Assert.Contains("Justina.Ui.Shared", page);
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Admin_core_assembly_does_not_depend_on_host_or_infrastructure_packages()
    {
        var core = Assembly.Load("Justina.AdminCore");
        var forbiddenReferences = core.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("Justina.Api", StringComparison.Ordinal)
                || name.StartsWith("Justina.Ui", StringComparison.Ordinal)
                || name.Contains("EntityFramework", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Supabase", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Bootstrap", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(forbiddenReferences);
    }
}
