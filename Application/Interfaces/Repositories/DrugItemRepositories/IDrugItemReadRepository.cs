using Application.Interfaces.Repositories.BaseRepositories;
using Domain.Entities;

namespace Application.Interfaces.Repositories.DrugItemRepositories;

public interface IDrugItemReadRepository : IReadRepository<DrugItem>
{
    Task<DrugItem?> GetByDrugAndPharmacyAsync(Guid drugId, Guid drugStoreId, CancellationToken cancellationToken);

    /// <summary>
    /// Цены указанных препаратов в указанных аптеках — одним запросом, для пакетной записи.
    /// Отбор пар (препарат, аптека) — на вызывающей стороне. Сущности отслеживаются контекстом.
    /// </summary>
    Task<List<DrugItem>> GetTrackedByDrugsAndPharmaciesAsync(IReadOnlyCollection<Guid> drugIds,
        IReadOnlyCollection<Guid> drugStoreIds, CancellationToken cancellationToken);
}