using System.Text.Json;

namespace Justina.Api.Features.ContractExtraction;

/// <summary>Reads only the bounded response contract used for review proposals.</summary>
public static class AiContractResponse
{
    public static bool TryRead(string? content, out ExtractedContractField[] fields)
    {
        fields = [];
        if (string.IsNullOrWhiteSpace(content) || content.Length > 200_000) return false;
        try
        {
            using var doc = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("fields", out var entries) ||
                entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 100)
                return false;
            var result = new List<ExtractedContractField>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String ||
                    !entry.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String ||
                    !entry.TryGetProperty("page", out var page) || page.ValueKind != JsonValueKind.Number || !page.TryGetInt32(out var number) ||
                    !entry.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String)
                    continue;
                result.Add(new ExtractedContractField(key.GetString()!, value.GetString()!, number, evidence.GetString()!));
            }
            fields = result.ToArray();
            return fields.Length > 0 || entries.GetArrayLength() == 0;
        }
        catch (JsonException) { return false; }
    }
}
