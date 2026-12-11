using System.Diagnostics;
using Application.Interfaces;
using Application.UseCases.Commands.DrugItemCommands;
using Domain.Entities;
using Infrastructure.Telemetry;
using MediatR;

namespace Infrastructure.Parsing;

public class ParsingManager
{
    /// <summary>Сколько цен копить перед записью в базу одной транзакцией.</summary>
    private const int BatchSize = 1000;


    private readonly List<IPharmacyParser> _parsers;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ParsingManager> _logger;

    public ParsingManager(IEnumerable<IPharmacyParser> parsers, IServiceScopeFactory scopeFactory,
        ILogger<ParsingManager> logger)
    {
        _parsers = parsers?.ToList() ?? throw new ArgumentNullException(nameof(parsers));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Запускает процесс парсинга всех аптек.
    /// </summary>
    public async Task ProcessAllPharmaciesAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Операция парсинга была отменена до начала выполнения.");
            return;
        }

        using var activity = DrugsEngineTelemetry.ParsingActivitySource.StartActivity("Parsing.ProcessAllPharmacies");
        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation("Запуск процесса парсинга аптек...");

        try
        {
            foreach (var parser in _parsers)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Операция парсинга была отменена во время обработки парсеров.");
                    break;
                }

                try
                {
                    _logger.LogInformation("Начинаем парсинг с использованием парсера: {ParserName}",
                        parser.GetType().Name);
                    await ProcessParserAsync(parser, cancellationToken);
                }
                catch (Exception ex)
                {
                    DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
                    _logger.LogError(ex, "Критическая ошибка при работе парсера {ParserName}", parser.GetType().Name);
                    // Продолжаем работу с другими парсерами
                }
            }
        }
        catch (Exception ex)
        {
            DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogCritical(ex, "Критическая ошибка в процессе парсинга всех аптек");
            throw;
        }
        finally
        {
            stopwatch.Stop();
            DrugsEngineTelemetry.ParsingDuration.Record(stopwatch.Elapsed.TotalSeconds);
            _logger.LogInformation("Процесс парсинга завершен за {ElapsedSeconds:0.00}s.", stopwatch.Elapsed.TotalSeconds);
        }
    }

    private async Task ProcessParserAsync(IPharmacyParser parser, CancellationToken cancellationToken)
    {
        try
        {
            var drugUrls = await parser.ParseDrugsLinksAsync();
            _logger.LogInformation("Получено {Count} URL для парсинга от парсера {ParserName}", drugUrls.Count,
                parser.GetType().Name);

            var processed = 0;
            var buffer = new List<DrugItem>(BatchSize);
            foreach (var url in drugUrls)
            {
                if (++processed % 100 == 0)
                    _logger.LogInformation("{ParserName}: обработано {Processed} из {Total} страниц",
                        parser.GetType().Name, processed, drugUrls.Count);
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Операция парсинга была отменена во время обработки URL.");
                    return;
                }

                _logger.LogDebug("Начинаем парсинг URL: {Url}", url);

                try
                {
                    var drugItems = await parser.ParseAsync(url, cancellationToken);
                    if (drugItems != null && drugItems.Any())
                    {
                        DrugsEngineTelemetry.DrugsParsedCounter.Add(drugItems.Count);
                        _logger.LogDebug("Успешно получено {Count} DrugItems с URL: {Url}", drugItems.Count, url);
                        buffer.AddRange(drugItems);
                        if (buffer.Count >= BatchSize)
                        {
                            await SaveBatchAsync(buffer, cancellationToken);
                            buffer.Clear();
                        }
                    }
                    else
                    {
                        _logger.LogDebug("Нет предложений на странице: {Url}", url);
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("Парсинг URL {Url} был отменен", url);
                    throw; // Пробрасываем исключение отмены выше
                }
                catch (Exception ex)
                {
                    DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
                    _logger.LogError(ex, "Ошибка при парсинге URL: {Url}", url);
                    // Продолжаем обработку следующих URL
                }
            }

            if (buffer.Count > 0)
                await SaveBatchAsync(buffer, cancellationToken);
        }
        catch (Exception ex)
        {
            DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
            _logger.LogError(ex, "Ошибка при обработке парсера {ParserName}", parser.GetType().Name);
            throw; // Пробрасываем исключение выше для обработки в ProcessAllPharmaciesAsync
        }
    }

    /// <summary>
    /// Записывает пачку цен одной транзакцией (<see cref="BulkCreateOrUpdateDrugItemsCommand"/>).
    /// Если пачка не записалась — пишет её построчно, чтобы одна плохая строка не теряла остальные.
    /// </summary>
    private async Task SaveBatchAsync(List<DrugItem> drugItems, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var result = await mediator.Send(new BulkCreateOrUpdateDrugItemsCommand(drugItems.ToList()), cancellationToken);
            _logger.LogInformation(
                "Пачка из {Count} цен записана за {ElapsedMs} мс: создано {Created}, обновлено {Updated}, новых препаратов {Drugs}, аптек {Stores}",
                drugItems.Count, stopwatch.ElapsedMilliseconds, result.ItemsCreated, result.ItemsUpdated,
                result.DrugsCreated, result.StoresCreated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
            _logger.LogWarning(ex, "Пачка из {Count} цен не записалась одной транзакцией — записываем построчно",
                drugItems.Count);
            await UpdateDatabaseAsync(drugItems, cancellationToken);
        }
    }

    /// <summary>
    /// Обновляет или добавляет цены в базе построчно. Каждая строка — в своей области DI (свой DbContext):
    /// ошибка одной строки не оставляет «грязный» контекст для остальных.
    /// </summary>
    private async Task UpdateDatabaseAsync(List<DrugItem> drugItems, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Начало обновления базы данных для {Count} DrugItems", drugItems.Count);
        var failed = 0;

        foreach (var drugItem in drugItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = _scopeFactory.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            try
            {
                await mediator.Send(new CreateOrUpdateDrugItemCommand(drugItem), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DrugsEngineTelemetry.ParsingErrorsCounter.Add(1);
                if (failed++ < 5)
                    _logger.LogError(ex, "Ошибка при сохранении цены {DrugName}", drugItem.Drug?.Name);
            }
        }

        if (failed > 0)
            _logger.LogWarning("Обновление базы: {Ok} сохранено, {Failed} с ошибками", drugItems.Count - failed, failed);
        else
            _logger.LogDebug("Обновление базы: {Ok} сохранено", drugItems.Count);
    }
}
