using System.Text.Json;

namespace Justina.Api.Features.ContractExtraction;

/// <summary>Reads only the bounded response contract used for review proposals.</summary>
public static class AiContractResponse
{
    public static bool TryRead(string? content, out ExtractedContractField[] fields)
        => TryRead(content, out fields, out _);

    public static bool TryRead(string? content, out ExtractedContractField[] fields, out string? failureCode)
        => TryRead(content, out fields, out _, out failureCode);

    public static bool TryRead(string? content, out ExtractedContractField[] fields, out AiPendingField[] pending, out string? failureCode)
    {
        fields = [];
        pending = [];
        failureCode = null;
        if (string.IsNullOrWhiteSpace(content)) { failureCode = "ai_empty_content"; return false; }
        if (content.Length > 200_000) { failureCode = "ai_response_too_large"; return false; }
        try
        {
            using var doc = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("fields", out var entries) ||
                entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 100)
            { failureCode = "ai_invalid_schema"; return false; }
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
            if (doc.RootElement.TryGetProperty("pending", out var pendingEntries))
            {
                if (pendingEntries.ValueKind != JsonValueKind.Array || pendingEntries.GetArrayLength() > 100)
                { failureCode = "ai_invalid_schema"; return false; }
                pending = pendingEntries.EnumerateArray()
                    .Where(entry => entry.ValueKind == JsonValueKind.Object &&
                        entry.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String &&
                        entry.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                        reason.GetString() is "absent" or "unreadable" or "ambiguous" or "conflicting")
                    .Select(entry => new AiPendingField(entry.GetProperty("key").GetString()!, entry.GetProperty("reason").GetString()!))
                    .Where(entry => ContractFieldExtractor.IsExtractionField(entry.Key)).ToArray();
            }
            if (fields.Length > 0 || entries.GetArrayLength() == 0) return true;
            failureCode = "ai_incomplete_fields";
            return false;
        }
        catch (JsonException) { failureCode = "ai_invalid_json"; return false; }
    }
}
