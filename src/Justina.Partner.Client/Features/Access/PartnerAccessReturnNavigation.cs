namespace Justina.Partner.Client.Features.Access;

internal static class PartnerAccessReturnNavigation
{
    public static string GetSafeReturnUrl(string? candidate, Uri applicationBaseUri)
    {
        ArgumentNullException.ThrowIfNull(applicationBaseUri);

        if (string.IsNullOrWhiteSpace(candidate)
            || candidate.Length > 2048
            || candidate[0] != '/'
            || candidate.StartsWith("//", StringComparison.Ordinal)
            || candidate.Contains('\\')
            || candidate.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || candidate.Any(char.IsControl)
            || !Uri.TryCreate(applicationBaseUri, candidate, out var target)
            || !string.Equals(target.Scheme, applicationBaseUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.Authority, applicationBaseUri.Authority, StringComparison.OrdinalIgnoreCase)
            || string.Equals(target.AbsolutePath.TrimEnd('/'), "/login", StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }

        return target.PathAndQuery + target.Fragment;
    }

    public static string? ReadQueryValue(string query, string key)
    {
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = part.Split('=', 2);
            var name = Uri.UnescapeDataString(values[0].Replace('+', ' '));
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                return values.Length == 2
                    ? Uri.UnescapeDataString(values[1].Replace('+', ' '))
                    : string.Empty;
            }
        }

        return null;
    }
}
