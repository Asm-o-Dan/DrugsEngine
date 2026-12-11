using System.Diagnostics;
using Application.UseCases.Commands.DrugItemCommands;
using Domain.Entities;
using Domain.ValueObjects;
using Infrastructure.Dal;
using Infrastructure.Parsing;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Api.Tests;

/// <summary>
/// Пакетная запись цен парсера (<see cref="BulkCreateOrUpdateDrugItemsCommand"/>) через настоящий PostgreSQL:
/// те же правила, что у построчной записи, но одной транзакцией на пачку.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class BulkParsingPipelineTests(ApiFactory factory, ITestOutputHelper output) : IAsyncLifetime
{
    // Ключи аптек этих тестов: 71…–74… (у остальных тестов коллекции — другие).
    private static readonly string[] StoreKeyPrefixes = ["71", "72", "73", "74"];
    private static readonly string[] DrugPrefixes = ["Пакетразол", "Флузамед", "Фармазолин", "Объёмин"];

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>База общая для коллекции: убираем свои строки, чтобы не сбивать подсчёты в тестах каталога.</summary>
    public async Task DisposeAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DrugsBotDbContext>();
        var storeIds = await db.DrugStores
            .Where(s => s.ExternalKey != null && s.ExternalKey.Length == 8 &&
                        StoreKeyPrefixes.Contains(s.ExternalKey.Substring(0, 2)) && s.ExternalKey.Substring(2, 3) == "000")
            .Select(s => s.Id).ToListAsync();
        var drugIds = (await db.Drugs.Select(d => new { d.Id, d.Name }).ToListAsync())
            .Where(d => DrugPrefixes.Any(d.Name.StartsWith)).Select(d => d.Id).ToList();
        await db.DrugItems.Where(i => storeIds.Contains(i.DrugStoreId) || drugIds.Contains(i.DrugId)).ExecuteDeleteAsync();
        await db.DrugStores.Where(s => storeIds.Contains(s.Id)).ExecuteDeleteAsync();
        await db.Drugs.Where(d => drugIds.Contains(d.Id)).ExecuteDeleteAsync();
    }

    private static DrugItem Offer(string network, string storeKey, string drugName, string manufacturer, decimal price,
        DateTime? priceUpdatedAt = null, string? hours = null)
    {
        var store = new DrugStore(new Address("Тирасполь", "ул. Пакетная", storeKey[^2..], 3300), 0, $"(533) {storeKey}", network);
        store.SetExternalKey(storeKey);
        if (hours != null) store.UpdateDetails(store.Address, store.PhoneNumber, hours, 46.82, 29.61);
        var drug = new Drug(drugName, manufacturer, "SI", new Country("Словения", "SI"));
        drug.SetDetails(ProductNameAnalyzer.DetectForm(drugName), ProductNameAnalyzer.DetectActiveIngredient(drugName));
        drug.SetMatchKey(ProductKey.Compute(drugName, manufacturer, drug.Form));
        return new DrugItem(1, price, drug, store, priceUpdatedAt);
    }

    private async Task<BulkSaveResult> SaveBatchAsync(params DrugItem[] items)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new BulkCreateOrUpdateDrugItemsCommand(items));
    }

    [Fact]
    public async Task SecondPass_UpdatesExistingRows_InsteadOfDuplicating()
    {
        const string name = "Пакетразол таб 40 мг №30";
        var firstSeen = new DateTime(2026, 11, 20, 6, 0, 0, DateTimeKind.Utc);
        var secondSeen = new DateTime(2026, 11, 23, 6, 46, 0, DateTimeKind.Utc);

        var first = await SaveBatchAsync(Offer("Доктор", "71000001", name, "KRKA", 70m, firstSeen, "8:00–20:00"));
        Assert.Equal((1, 0, 1, 1), (first.ItemsCreated, first.ItemsUpdated, first.DrugsCreated, first.StoresCreated));

        int numberAfterFirstPass;
        await using (var scope = factory.Services.CreateAsyncScope())
            numberAfterFirstPass = (await scope.ServiceProvider.GetRequiredService<DrugsBotDbContext>()
                .DrugStores.SingleAsync(s => s.ExternalKey == "71000001")).Number;
        Assert.True(numberAfterFirstPass > 0);

        // Парсер на каждом проходе создаёт новые объекты с новыми Id.
        var second = await SaveBatchAsync(Offer("Доктор", "71000001", name, "KRKA", 65m, secondSeen, "8:00–21:00"));
        Assert.Equal((0, 1, 0, 0), (second.ItemsCreated, second.ItemsUpdated, second.DrugsCreated, second.StoresCreated));

        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<DrugsBotDbContext>();
        var store = await db.DrugStores.SingleAsync(s => s.ExternalKey == "71000001");
        Assert.Equal(numberAfterFirstPass, store.Number);
        Assert.Equal("8:00–21:00", store.Hours);

        var drug = await db.Drugs.SingleAsync(d => d.Name == name);
        Assert.Equal("SI", drug.CountryCodeId);
        var item = await db.DrugItems.SingleAsync(i => i.DrugId == drug.Id);
        Assert.Equal(65m, item.Cost);
        Assert.Equal(secondSeen, item.UpdatedAt);
    }

    [Fact]
    public async Task OneBatch_JoinsSameProductAcrossNetworks_AndNumbersNewStores()
    {
        var result = await SaveBatchAsync(
            Offer("Доктор", "72000001", "Флузамед капс 150мг №1(Флуконазол)", "World Medicine", 30m),
            Offer("Доктор", "72000002", "Флузамед капс 150мг №1(Флуконазол)", "World Medicine", 31m),
            Offer("Доктор", "72000001", "Флузамед капс 150мг №1(Флуконазол)", "World Medicine", 29m), // повтор: побеждает последняя цена
            Offer("Столетник", "72000003", "Флузамед 150мг №1 капс.(флуконазол)", "World Medicine", 28m));

        Assert.Equal(1, result.DrugsCreated); // одно наименование из двух сетей — один препарат
        Assert.Equal(3, result.StoresCreated);
        Assert.Equal(3, result.ItemsCreated);

        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<DrugsBotDbContext>();
        var drug = Assert.Single(await db.Drugs.Where(d => d.Name.StartsWith("Флузамед")).ToListAsync());
        var prices = await db.DrugItems.Where(i => i.DrugId == drug.Id)
            .OrderBy(i => i.DrugStore!.ExternalKey).Select(i => i.Cost).ToListAsync();
        Assert.Equal(new[] { 29m, 31m, 28m }, prices);

        var doctorNumbers = await db.DrugStores
            .Where(s => s.ExternalKey == "72000001" || s.ExternalKey == "72000002")
            .Select(s => s.Number).ToListAsync();
        Assert.Equal(2, doctorNumbers.Distinct().Count());
        Assert.All(doctorNumbers, n => Assert.True(n > 0));
    }

    [Fact]
    public async Task Batch_FindsDrugCreatedByRowByRowPath()
    {
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new CreateOrUpdateDrugItemCommand(
                Offer("Доктор", "73000001", "Фармазолин капли назальные 0,05% 10мл д/детей (ксилометазолин)*", "Фармак", 20m)));

        var result = await SaveBatchAsync(
            Offer("Столетник", "73000002", "Фармазолин 0,05% 10мл капли назальные для детей (Ксилометазолин)", "Фармак", 21m));

        Assert.Equal(0, result.DrugsCreated);
        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<DrugsBotDbContext>();
        var drug = Assert.Single(await db.Drugs.Where(d => d.Name.StartsWith("Фармазолин")).ToListAsync());
        Assert.Equal(2, await db.DrugItems.CountAsync(i => i.DrugId == drug.Id));
    }

    [Fact]
    public async Task ThousandRows_CreatedThenUpdated_WithoutDuplicates()
    {
        // 20 аптек × 50 препаратов = 1000 цен — одна пачка ParsingManager.
        List<DrugItem> Batch(decimal shift) =>
            (from s in Enumerable.Range(1, 20)
             from d in Enumerable.Range(1, 50)
             select Offer("Доктор", $"740{s:D5}", $"Объёмин таб {d}мг №{d}", "Bulk Pharma", 10m + d + shift)).ToList();

        var sw = Stopwatch.StartNew();
        var created = await SaveBatchAsync(Batch(0).ToArray());
        var createMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var updated = await SaveBatchAsync(Batch(1).ToArray());
        var updateMs = sw.ElapsedMilliseconds;
        output.WriteLine($"1000 цен: создание {createMs} мс, обновление {updateMs} мс");

        Assert.Equal((1000, 0, 50, 20), (created.ItemsCreated, created.ItemsUpdated, created.DrugsCreated, created.StoresCreated));
        Assert.Equal((0, 1000, 0, 0), (updated.ItemsCreated, updated.ItemsUpdated, updated.DrugsCreated, updated.StoresCreated));

        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<DrugsBotDbContext>();
        var costs = await db.DrugItems.Where(i => i.Drug!.Manufacturer == "Bulk Pharma").Select(i => i.Cost).ToListAsync();
        Assert.Equal(1000, costs.Count);
        Assert.Equal(Enumerable.Range(1, 50).Sum(d => 11m + d) * 20, costs.Sum());
    }
}
