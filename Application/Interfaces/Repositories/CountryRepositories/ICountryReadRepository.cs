using Application.Interfaces.Repositories.BaseRepositories;
using Domain.Entities;

namespace Application.Interfaces.Repositories.CountryRepositories;

public interface ICountryReadRepository: IReadRepository<Country>
{
    Task<Country?> GetByCodeAsync(string countryCode, CancellationToken cancellationToken);

    /// <summary>Коды из списка, которые уже есть в справочнике стран.</summary>
    Task<HashSet<string>> GetExistingCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);
}