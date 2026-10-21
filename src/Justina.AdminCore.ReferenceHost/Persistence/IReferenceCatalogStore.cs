using Justina.AdminCore.ReferenceHost.Catalog;

namespace Justina.AdminCore.ReferenceHost.Persistence;

public interface IReferenceCatalogStore
{
    Task<ReferenceCatalog> ReadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(ReferenceCatalog catalog, CancellationToken cancellationToken = default);
}
