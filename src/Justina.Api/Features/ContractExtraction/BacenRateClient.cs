using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Justina.Api.Features.ContractExtraction;

public sealed record BacenRateResult(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("serie_sgs")] int Series,
    [property: JsonPropertyName("data_consulta")] string ConsultationDate,
    [property: JsonPropertyName("competencia")] string? ReferenceMonth,
    [property: JsonPropertyName("taxa_percentual_aa")] decimal? AnnualRate,
    [property: JsonPropertyName("fonte")] string Source,
    [property: JsonPropertyName("mensagem")] string? Message);

public sealed class BacenRateClient(HttpClient http, TimeProvider clock)
{
    public const string Source = "https://api.bcb.gov.br/dados/serie/bcdata.sgs.20769/dados/ultimos/1?formato=json";
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public async Task<BacenRateResult> GetLatestAsync(CancellationToken cancellationToken)
    {
        var date = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), SaoPaulo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        BacenRateResult Failed(string status, string message) => new(status, 20769, date, null, null, Source, message);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await http.GetAsync(Source, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return Failed("erro_consulta", "Não foi possível consultar o Banco Central.");
            if (response.Content.Headers.ContentLength > 16384) return Failed("erro_consulta", "Resposta do Banco Central excedeu o limite permitido.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var reader = new StreamReader(stream);
            var buffer = new char[16385];
            var length = 0;
            while (length < buffer.Length)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(length), timeout.Token);
                if (count == 0) break;
                length += count;
            }
            if (length == buffer.Length) return Failed("erro_consulta", "Resposta do Banco Central excedeu o limite permitido.");
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Failed("erro_consulta", "Resposta do Banco Central em formato inesperado.");
            if (doc.RootElement.GetArrayLength() == 0) return Failed("sem_dado", "O Banco Central não retornou dados para a série.");
            if (doc.RootElement.GetArrayLength() != 1) return Failed("erro_consulta", "Resposta do Banco Central em formato inesperado.");
            var item = doc.RootElement[0];
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String ||
                !DateOnly.TryParseExact(data.GetString(), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var reference) ||
                !item.TryGetProperty("valor", out var value) || value.ValueKind != JsonValueKind.String ||
                !decimal.TryParse(value.GetString(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var rate) || rate < 0)
                return Failed("erro_consulta", "O Banco Central retornou um registro inválido.");
            return new("ok", 20769, date, reference.ToString("yyyy-MM", CultureInfo.InvariantCulture), rate, Source, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return Failed("erro_consulta", "A consulta ao Banco Central excedeu o tempo limite."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        { return Failed("erro_consulta", "Não foi possível ler a resposta do Banco Central."); }
    }
}
