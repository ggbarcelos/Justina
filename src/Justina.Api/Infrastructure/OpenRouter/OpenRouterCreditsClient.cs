using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Justina.Api.Infrastructure.OpenRouter;

/// <summary>Reads account credits with a server-side OpenRouter management key.</summary>
public sealed class OpenRouterCreditsClient(HttpClient httpClient)
{
    public async Task<OpenRouterCreditBalance> GetBalanceAsync(string managementKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(managementKey);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/credits");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", managementKey);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CreditResponse>(cancellationToken)
            .ConfigureAwait(false);
        if (payload?.Data?.TotalCredits is not decimal purchased || payload.Data.TotalUsage is not decimal used
            || purchased < 0 || used < 0)
        {
            throw new InvalidDataException("The OpenRouter credit response is invalid.");
        }

        return new OpenRouterCreditBalance(purchased, used, purchased - used);
    }

    private sealed record CreditResponse([property: JsonPropertyName("data")] CreditData? Data);
    private sealed record CreditData(
        [property: JsonPropertyName("total_credits")] decimal? TotalCredits,
        [property: JsonPropertyName("total_usage")] decimal? TotalUsage);
}

public sealed record OpenRouterCreditBalance(decimal TotalCreditsUsd, decimal TotalUsageUsd, decimal RemainingUsd);
