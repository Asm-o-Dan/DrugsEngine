using Application.Interfaces;
using Application.Interfaces.Repositories.CountryRepositories;
using Application.Interfaces.Repositories.DrugItemRepositories;
using Application.Interfaces.Repositories.DrugRepositories;
using Application.Interfaces.Repositories.DrugStoreRepositories;
using Domain.Entities;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.UseCases.Commands.DrugItemCommands;

/// <summary>
/// Пакетная версия <see cref="CreateOrUpdateDrugItemCommandHandler"/> с теми же правилами сопоставления:
/// препарат — по «название + производитель», затем по ключу сопоставления (MatchKey);
/// аптека — по ключу источника (ExternalKey) или номеру в сети; новым аптекам назначается следующий номер.
/// Вместо 4–6 обращений к БД на каждую цену — 6–7 запросов на всю пачку и один SaveChanges в одной транзакции.
/// </summary>
public class BulkCreateOrUpdateDrugItemsCommandHandler(
    IDrugReadRepository drugReadRepository,
    IDrugWriteRepository drugWriteRepository,
    IDrugStoreReadRepository drugStoreReadRepository,
    IDrugStoreWriteRepository drugStoreWriteRepository,
    IDrugItemReadRepository drugItemReadRepository,
    IDrugItemWriteRepository drugItemWriteRepository,
    ICountryReadRepository countryReadRepository,
    ICountryWriteRepository countryWriteRepository,
    IUnitOfWork unitOfWork,
    ILogger<BulkCreateOrUpdateDrugItemsCommandHandler> logger)
    : IRequestHandler<BulkCreateOrUpdateDrugItemsCommand, BulkSaveResult>
{
    /// <summary>Аптека определяется ключом источника, а если его нет — номером в сети.</summary>
    private readonly record struct StoreKey(string Network, string? ExternalKey, int Number)
    {
        public static StoreKey Of(DrugStore s) =>
            s.ExternalKey is { } key ? new StoreKey(s.DrugNetwork, key, 0) : new StoreKey(s.DrugNetwork, null, s.Number);
    }

    private readonly record struct DrugKey(string Name, string Manufacturer)
    {
        public static DrugKey Of(Drug d) => new(d.Name, d.Manufacturer);
    }

    public async Task<BulkSaveResult> Handle(BulkCreateOrUpdateDrugItemsCommand request, CancellationToken cancellationToken)
    {
        var parsed = request.Items.Where(i => i.Drug != null && i.DrugStore != null).ToList();
        var skipped = request.Items.Count - parsed.Count;
        if (skipped > 0)
            logger.LogWarning("Пакетная запись: пропущено {Skipped} цен без препарата или аптеки.", skipped);
        if (parsed.Count == 0)
            return new BulkSaveResult(0, 0, 0, 0, skipped);

        // ExecuteTransactionAsync сам вызывает SaveChanges и коммит, при ошибке — откат и очистку ChangeTracker.
        return await unitOfWork.ExecuteTransactionAsync(async () =>
        {
            var (storeIds, storesCreated) = await ResolveStoresAsync(parsed.Select(i => i.DrugStore!).ToList(), cancellationToken);
            var (drugIds, drugsCreated) = await ResolveDrugsAsync(parsed.Select(i => i.Drug!).ToList(), cancellationToken);
            var (created, updated) = await UpsertItemsAsync(parsed, drugIds, storeIds, cancellationToken);

            logger.LogDebug(
                "Пакетная запись: {Total} цен → создано {Created}, обновлено {Updated}; новых препаратов {Drugs}, аптек {Stores}",
                parsed.Count, created, updated, drugsCreated, storesCreated);
            return new BulkSaveResult(created, updated, drugsCreated, storesCreated, skipped);
        }, cancellationToken);
    }

    private async Task<(Dictionary<StoreKey, Guid> Ids, int Created)> ResolveStoresAsync(
        List<DrugStore> incoming, CancellationToken cancellationToken)
    {
        // Последнее вхождение — самые свежие данные аптеки.
        var distinct = incoming.GroupBy(StoreKey.Of).Select(g => g.Last()).ToList();
        var networks = distinct.Select(s => s.DrugNetwork).ToHashSet();
        var externalKeys = distinct.Where(s => s.ExternalKey != null).Select(s => s.ExternalKey!).ToHashSet();
        var numbers = distinct.Where(s => s.ExternalKey == null).Select(s => s.Number).ToHashSet();

        var existing = await drugStoreReadRepository.GetTrackedByKeysAsync(networks, externalKeys, numbers, cancellationToken);
        var byExternalKey = existing.Where(s => s.ExternalKey != null)
            .ToDictionary(s => (s.DrugNetwork, s.ExternalKey!));
        var byNumber = existing.ToDictionary(s => (s.DrugNetwork, s.Number));

        Dictionary<string, int>? maxNumbers = null;
        var ids = new Dictionary<StoreKey, Guid>();
        var toCreate = new List<DrugStore>();

        foreach (var store in distinct)
        {
            var found = store.ExternalKey is { } key
                ? byExternalKey.GetValueOrDefault((store.DrugNetwork, key))
                : byNumber.GetValueOrDefault((store.DrugNetwork, store.Number));

            if (found != null)
            {
                // Сущность отслеживается — изменения уйдут в общий SaveChanges.
                if (found.UpdateDetails(store.Address, store.PhoneNumber, store.Hours, store.Latitude, store.Longitude))
                    logger.LogInformation("Обновлены данные аптеки {Network} №{Number}", found.DrugNetwork, found.Number);
                ids[StoreKey.Of(store)] = found.Id;
                continue;
            }

            // Новый объект вместо разобранного: исходный остаётся нетронутым для повторной записи.
            var fresh = new DrugStore(store.Address, store.Number, store.PhoneNumber, store.DrugNetwork);
            if (store.ExternalKey != null) fresh.SetExternalKey(store.ExternalKey);
            fresh.UpdateDetails(store.Address, store.PhoneNumber, store.Hours, store.Latitude, store.Longitude);

            maxNumbers ??= await drugStoreReadRepository.GetMaxNumbersAsync(networks, cancellationToken);
            var max = maxNumbers.GetValueOrDefault(store.DrugNetwork);
            // Номера у источника нет — назначаем следующий свободный в сети, дальше он не меняется.
            if (store.ExternalKey is not null || store.Number <= 0)
                fresh.AssignNumber(max + 1);
            maxNumbers[store.DrugNetwork] = Math.Max(max, fresh.Number);

            logger.LogInformation("Новая аптека {Network} №{Number}: {City}, {Street} {House}",
                fresh.DrugNetwork, fresh.Number, fresh.Address.City, fresh.Address.Street, fresh.Address.House);
            toCreate.Add(fresh);
            ids[StoreKey.Of(store)] = fresh.Id;
        }

        if (toCreate.Count > 0)
            await drugStoreWriteRepository.AddRangeAsync(toCreate, cancellationToken);
        return (ids, toCreate.Count);
    }

    private async Task<(Dictionary<DrugKey, Guid> Ids, int Created)> ResolveDrugsAsync(
        List<Drug> incoming, CancellationToken cancellationToken)
    {
        var distinct = incoming.GroupBy(DrugKey.Of).Select(g => g.Last()).ToList();

        var exact = (await drugReadRepository.GetTrackedByNamesAsync(distinct.Select(d => d.Name).ToHashSet(), cancellationToken))
            .ToDictionary(DrugKey.Of);

        // Тот же товар другой сети: ищем по ключу сопоставления только то, что не нашлось точно.
        var matchKeys = distinct
            .Where(d => d.MatchKey != null && !exact.ContainsKey(DrugKey.Of(d)))
            .Select(d => d.MatchKey!)
            .ToHashSet();
        var byMatchKey = new Dictionary<string, Drug>();
        foreach (var drug in await drugReadRepository.GetTrackedByMatchKeysAsync(matchKeys, cancellationToken))
            byMatchKey.TryAdd(drug.MatchKey!, drug); // запрос упорядочен по Id — берём первый, как одиночный обработчик

        var countryCodes = distinct.Where(d => d.Country != null).Select(d => d.Country!.Code).ToHashSet();
        var knownCountries = await countryReadRepository.GetExistingCodesAsync(countryCodes, cancellationToken);
        var newCountries = new List<Country>();

        var ids = new Dictionary<DrugKey, Guid>();
        var toCreate = new List<Drug>();

        foreach (var drug in distinct)
        {
            var existing = exact.GetValueOrDefault(DrugKey.Of(drug))
                           ?? (drug.MatchKey is { } key ? byMatchKey.GetValueOrDefault(key) : null);
            if (existing != null)
            {
                // Источник мог начать указывать форму или действующее вещество — дополняем.
                var keyChanged = existing.MatchKey is null && drug.MatchKey is not null;
                if (keyChanged) existing.SetMatchKey(drug.MatchKey);
                if (existing.SetDetails(drug.Form, drug.ActiveIngredient) | keyChanged)
                    existing.MarkForRepublish(); // текст для эмбеддинга изменился
                ids[DrugKey.Of(drug)] = existing.Id;
                continue;
            }

            string? countryCode = null;
            if (drug.Country is { } country)
            {
                countryCode = country.Code;
                if (knownCountries.Add(country.Code))
                    newCountries.Add(new Country(country.Name, country.Code));
            }

            // PublishedAt = null: в Kafka препарат отправит DrugPublishWorker.
            var fresh = new Drug(drug.Name, drug.Manufacturer, countryCode, null);
            fresh.SetDetails(drug.Form, drug.ActiveIngredient);
            fresh.SetMatchKey(drug.MatchKey);
            toCreate.Add(fresh);
            ids[DrugKey.Of(drug)] = fresh.Id;

            // Следующий препарат пачки с тем же ключом сопоставления — это тот же товар.
            if (fresh.MatchKey != null)
                byMatchKey.TryAdd(fresh.MatchKey, fresh);
        }

        if (newCountries.Count > 0)
            await countryWriteRepository.AddRangeAsync(newCountries, cancellationToken);
        if (toCreate.Count > 0)
            await drugWriteRepository.AddRangeAsync(toCreate, cancellationToken);
        return (ids, toCreate.Count);
    }

    private async Task<(int Created, int Updated)> UpsertItemsAsync(List<DrugItem> parsed,
        Dictionary<DrugKey, Guid> drugIds, Dictionary<StoreKey, Guid> storeIds, CancellationToken cancellationToken)
    {
        // Одна цена препарата в одной аптеке: при повторах в пачке побеждает последняя.
        var latest = new Dictionary<(Guid DrugId, Guid StoreId), DrugItem>();
        foreach (var item in parsed)
            latest[(drugIds[DrugKey.Of(item.Drug!)], storeIds[StoreKey.Of(item.DrugStore!)])] = item;

        var existing = (await drugItemReadRepository.GetTrackedByDrugsAndPharmaciesAsync(
                latest.Keys.Select(k => k.DrugId).ToHashSet(),
                latest.Keys.Select(k => k.StoreId).ToHashSet(),
                cancellationToken))
            .ToDictionary(i => (i.DrugId, i.DrugStoreId));

        var toCreate = new List<DrugItem>();
        var updated = 0;
        foreach (var ((drugId, storeId), item) in latest)
        {
            if (existing.TryGetValue((drugId, storeId), out var row))
            {
                // Дату цены берём только от источника; без неё дата сдвинется лишь при изменении цены.
                row.UpdateDrugCountAndCost(item.Count, item.Cost, item.ReportedPriceUpdatedAt, item.StockLevel);
                updated++;
            }
            else
            {
                toCreate.Add(new DrugItem(drugId, storeId, item.Count, item.Cost,
                    priceUpdatedAt: item.ReportedPriceUpdatedAt, stockLevel: item.StockLevel));
            }
        }

        if (toCreate.Count > 0)
            await drugItemWriteRepository.AddRangeAsync(toCreate, cancellationToken);
        return (toCreate.Count, updated);
    }
}
