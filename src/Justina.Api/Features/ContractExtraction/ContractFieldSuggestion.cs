using System.Text.Json;
using System.Text.RegularExpressions;

namespace Justina.Api.Features.ContractExtraction;

public sealed record ContractFieldSuggestion(string Value, string Source)
{
    public static bool TryRead(string key, IReadOnlyList<ExtractedContractField> selected, string? json,
        out ContractFieldSuggestion? suggestion)
    {
        suggestion = null;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var result = JsonDocument.Parse(json);
            if (result.RootElement.ValueKind != JsonValueKind.Object ||
                !result.RootElement.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                return false;
            var maximum = key is "collateral" or "guarantor" ? selected.Count : 1;
            if (parts.GetArrayLength() > maximum) return false;

            var values = new List<string>();
            var pages = new SortedSet<int>();
            var used = new HashSet<int>();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("index", out var index) ||
                    index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var position) ||
                    position < 0 || position >= selected.Count || !used.Add(position) ||
                    !part.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String ||
                    text.GetString()?.Trim() is not { Length: > 0 } excerpt || excerpt.Contains('\0'))
                    return false;

                var candidate = selected[position];
                if (excerpt != candidate.Value.Trim() &&
                    (!excerpt.Contains(candidate.Value.Trim(), StringComparison.Ordinal) ||
                     !candidate.Evidence.Contains(excerpt, StringComparison.Ordinal)))
                    return false;

                values.Add(Regex.Replace(excerpt, @"\s+", " "));
                pages.Add(candidate.Page);
            }

            if (values.Count == 0) return true;
            var value = string.Join('\n', values.Distinct());
            var source = pages.Count == 1 ? $"Contrato · página {pages.Min}"
                : $"Contrato · páginas {string.Join(", ", pages)}";
            if (value.Length > 4000 || source.Length > 500) return false;
            suggestion = new(value, source);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
