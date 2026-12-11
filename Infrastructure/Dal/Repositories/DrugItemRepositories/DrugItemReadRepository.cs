using Application.Interfaces.Repositories.DrugItemRepositories;
using Domain.Entities;
using Domain.ValueObjects;
using Infrastructure.Dal.Repositories.BaseRepositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Dal.Repositories.DrugItemRepositories;

public class DrugItemReadRepository(DrugsBotDbContext dbContext) : ReadRepository<DrugItem>(dbContext),IDrugItemReadRepository
{
    public async Task<DrugItem?> GetByDrugAndPharmacyAsync(Guid drugId, Guid drugStoreId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.DrugItems.AsNoTracking().
            FirstOrDefaultAsync(item =>
            item.DrugId == drugId && item.DrugStoreId == drugStoreId, cancellationToken);
    }

    public async Task<List<DrugItem>> GetTrackedByDrugsAndPharmaciesAsync(IReadOnlyCollection<Guid> drugIds,
        IReadOnlyCollection<Guid> drugStoreIds, CancellationToken cancellationToken)
    {
        if (drugIds.Count == 0 || drugStoreIds.Count == 0) return [];
        return await _dbContext.DrugItems
            .Where(item => drugIds.Contains(item.DrugId) && drugStoreIds.Contains(item.DrugStoreId))
            .ToListAsync(cancellationToken);
    }
}
