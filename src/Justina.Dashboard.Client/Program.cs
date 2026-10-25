using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Justina.Dashboard.Client;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp =>
{
    var client = new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
    var clientVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    client.DefaultRequestHeaders.Add("X-Justina-Client-Version", clientVersion);
    return client;
});

await builder.Build().RunAsync();
