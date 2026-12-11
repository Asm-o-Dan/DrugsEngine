using Application.Interfaces.Repositories.CountryRepositories;
using Infrastructure.Dal.Repositories.BaseRepositories;
using ISO3166;
using Microsoft.EntityFrameworkCore;
using Country = Domain.Entities.Country;

namespace Infrastructure.Dal.Repositories.CountryRepositories;

public class CountryReadRepository(DrugsBotDbContext dbContext)
    : ReadRepository<Country>(dbContext), ICountryReadRepository
{
    public async Task<Country?> GetByCodeAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Countries.AsNoTracking().FirstOrDefaultAsync(x => x.Code == countryCode, cancellationToken);
    }

    public async Task<HashSet<string>> GetExistingCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        if (codes.Count == 0) return [];
        var existing = await _dbContext.Countries.AsNoTracking()
            .Where(x => codes.Contains(x.Code))
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);
        return existing.ToHashSet();
    }
}