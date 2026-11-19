using System.Text.Json;

namespace Justina.Api.Infrastructure.Microsoft365;

internal sealed class SchedulingTokenProvider(HttpClient client, IConfiguration config) : IGraphAccessTokenProvider
{
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(config["Scheduling:TenantId"], out var tenant) ||
            !Guid.TryParse(config["Scheduling:ClientId"], out var clientId) ||
            string.IsNullOrWhiteSpace(config["Scheduling:ClientSecret"]))
            throw new HttpRequestException("Scheduling calendar credentials are unavailable.");
        using var form = new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["grant_type"] = "client_credentials", ["scope"] = "https://graph.microsoft.com/.default",
            ["client_id"] = clientId.ToString(), ["client_secret"] = config["Scheduling:ClientSecret"]!
        });
        using var response = await client.PostAsync($"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token", form, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (!payload.RootElement.TryGetProperty("access_token", out var token) || string.IsNullOrWhiteSpace(token.GetString()))
            throw new HttpRequestException("Scheduling calendar credential was rejected.");
        return token.GetString()!;
    }
}
