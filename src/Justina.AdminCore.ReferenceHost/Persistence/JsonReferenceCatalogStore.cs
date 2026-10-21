using System.Text.Json;
using Justina.AdminCore.ReferenceHost.Catalog;

namespace Justina.AdminCore.ReferenceHost.Persistence;

public sealed class JsonReferenceCatalogStore(string filePath) : IReferenceCatalogStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _filePath = Path.GetFullPath(filePath);

    public async Task<ReferenceCatalog> ReadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_filePath))
            {
                var defaults = ReferenceCatalogDefaults.Create();
                await WriteAtomicallyAsync(defaults, cancellationToken);
                return defaults;
            }

            await using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            var catalog = await JsonSerializer.DeserializeAsync<ReferenceCatalog>(stream, JsonOptions, cancellationToken)
                ?? throw new InvalidDataException("The reference catalog file is empty or invalid.");

            ReferenceCatalogContract.Validate(catalog);
            return catalog;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ReferenceCatalog catalog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ReferenceCatalogContract.Validate(catalog);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await WriteAtomicallyAsync(catalog, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteAtomicallyAsync(ReferenceCatalog catalog, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("The reference catalog path must include a directory.");
        Directory.CreateDirectory(directory);

        var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, catalog, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
