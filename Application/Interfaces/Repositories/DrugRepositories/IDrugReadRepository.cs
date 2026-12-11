using Application.Interfaces.Repositories.BaseRepositories;
using Domain.Entities;

namespace Application.Interfaces.Repositories.DrugRepositories;

public interface IDrugReadRepository: IReadRepository<Drug>
{
    Task<Drug?> GetByNameAsync(string drugName, CancellationToken cancellationToken);

    /// <summary>Препарат определяется парой «название + производитель».</summary>
    Task<Drug?> GetByNameAndManufacturerAsync(string drugName, string manufacturer, CancellationToken cancellationToken);

    /// <summary>Тот же товар, записанный другой сетью по-другому (см. Drug.MatchKey).</summary>
    Task<Drug?> GetByMatchKeyAsync(string matchKey, CancellationToken cancellationToken);

    /// <summary>
    /// Препараты с любым из названий — одним запросом, для пакетной записи.
    /// Сущности отслеживаются контекстом: изменения сохранятся вместе с пачкой.
    /// </summary>
    Task<List<Drug>> GetTrackedByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>
    /// Препараты с любым из ключей сопоставления, упорядоченные по Id (как <see cref="GetByMatchKeyAsync"/>).
    /// Сущности отслеживаются контекстом.
    /// </summary>
    Task<List<Drug>> GetTrackedByMatchKeysAsync(IReadOnlyCollection<string> matchKeys, CancellationToken cancellationToken);
}