using Application.Interfaces.Repositories.DrugRepositories;
using Domain.Entities;
using Infrastructure.Dal.Repositories.BaseRepositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Dal.Repositories.DrugRepositories;

public class DrugReadRepository(DrugsBotDbContext dbContext) : ReadRepository<Drug>(dbContext), IDrugReadRepository
{
    public async Task<Drug?> GetByNameAsync(string drugName, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Drugs.AsNoTracking().FirstOrDefaultAsync(x => x.Name == drugName, cancellationToken);
    }

    public async Task<Drug?> GetByNameAndManufacturerAsync(string drugName, string manufacturer, CancellationToken cancellationToken)
    {
        return await _dbContext.Drugs.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Name == drugName && x.Manufacturer == manufacturer, cancellationToken);
    }

    public async Task<Drug?> GetByMatchKeyAsync(string matchKey, CancellationToken cancellationToken)
    {
        return await _dbContext.Drugs.AsNoTracking()
            .Where(x => x.MatchKey == matchKey)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
