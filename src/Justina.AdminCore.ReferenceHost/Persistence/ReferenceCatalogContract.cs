using Justina.AdminCore.ReferenceHost.Catalog;

namespace Justina.AdminCore.ReferenceHost.Persistence;

internal static class ReferenceCatalogContract
{
    public static void Validate(ReferenceCatalog catalog)
    {
        if (catalog.SchemaVersion != 1)
        {
            throw new InvalidDataException($"Unsupported reference catalog schema version: {catalog.SchemaVersion}.");
        }

        RequireKey(catalog.HostKey, nameof(catalog.HostKey));
        RequireText(catalog.HostName, nameof(catalog.HostName));

        var moduleKeys = UniqueKeys(catalog.Modules.Select(module => module.Key), "module");
        var actionKeys = UniqueKeys(catalog.Actions.Select(action => action.Key), "action");
        _ = UniqueKeys(catalog.Menus.Select(menu => menu.Key), "menu");

        foreach (var module in catalog.Modules)
        {
            RequireText(module.Label, "module label");
            _ = UniqueKeys(module.Resources.Select(resource => resource.Key), $"resource in {module.Key}");

            foreach (var resource in module.Resources)
            {
                RequireText(resource.Label, "resource label");
                foreach (var actionKey in resource.ActionKeys)
                {
                    if (!actionKeys.Contains(actionKey))
                    {
                        throw new InvalidDataException($"Resource '{resource.Key}' refers to unknown action '{actionKey}'.");
                    }
                }
            }
        }

        foreach (var action in catalog.Actions)
        {
            RequireText(action.Label, "action label");
        }

        foreach (var menu in catalog.Menus)
        {
            RequireText(menu.Label, "menu label");
            if (!moduleKeys.Contains(menu.ModuleKey))
            {
                throw new InvalidDataException($"Menu '{menu.Key}' refers to unknown module '{menu.ModuleKey}'.");
            }
        }
    }

    private static HashSet<string> UniqueKeys(IEnumerable<string> keys, string description)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            RequireKey(key, $"{description} key");
            if (!result.Add(key))
            {
                throw new InvalidDataException($"Duplicate {description} key '{key}'.");
            }
        }

        return result;
    }

    private static void RequireKey(string? value, string description)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            throw new InvalidDataException($"The {description} must use letters, numbers, hyphens, or underscores.");
        }
    }

    private static void RequireText(string? value, string description)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"The {description} cannot be empty.");
        }
    }
}
