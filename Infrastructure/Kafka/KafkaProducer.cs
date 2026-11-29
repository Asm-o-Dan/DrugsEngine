using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Application.Interfaces;
using Confluent.Kafka;
using Domain.Entities;
using Infrastructure.Configuration;
using Infrastructure.Telemetry;
using Microsoft.Extensions.Options;

namespace Infrastructure.Kafka;

/// <summary>
/// Отправляет препараты в Kafka для векторизации (DrugsEnginePythonService). Один продюсер на приложение.
/// Возвращает только те Id, доставку которых подтвердил брокер (Acks.All) — остальные будут отправлены повторно.
/// Контекст трассировки (W3C traceparent/tracestate) передаётся в заголовках сообщения.
/// </summary>
public sealed class KafkaProducer : IKafkaProducer, IDisposable
{
    private const string DefaultTopic = "drugs";
    private const string DefaultBootstrapServers = "kafka:9092";

    private readonly ILogger<KafkaProducer> _logger;
    private readonly Lazy<IProducer<string, string>> _producer;
    private readonly bool _ownsProducer;
    private int _disposedState;

    public string Topic { get; }
    public string BootstrapServers { get; }
    public bool IsDisposed => Volatile.Read(ref _disposedState) != 0;

    /// <param name="producer">Готовый продюсер (для тестов); его жизненным циклом управляет вызывающая сторона.</param>
    public KafkaProducer(IOptions<KafkaOptions> options, ILogger<KafkaProducer> logger,
        IProducer<string, string>? producer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var settings = options.Value;
        Topic = string.IsNullOrWhiteSpace(settings.Topic) ? DefaultTopic : settings.Topic.Trim();
        BootstrapServers = string.IsNullOrWhiteSpace(settings.BootstrapServers)
            ? DefaultBootstrapServers
            : settings.BootstrapServers.Trim();

        if (producer != null)
        {
            _producer = new Lazy<IProducer<string, string>>(producer);
            _ownsProducer = false;
        }
        else
        {
            // Создаём лениво: приложение стартует, даже если брокер недоступен или Kafka отключена.
            _producer = new Lazy<IProducer<string, string>>(() =>
                new ProducerBuilder<string, string>(new ProducerConfig
                    {
                        BootstrapServers = BootstrapServers,
                        Acks = Acks.All,
                        EnableIdempotence = true,
                        MessageTimeoutMs = 15_000,
                    })
                    .SetErrorHandler((_, e) =>
                    {
                        DrugsEngineTelemetry.KafkaProduceErrorsCounter.Add(1);
                        _logger.LogWarning("Kafka: {Reason} (Fatal={IsFatal})", e.Reason, e.IsFatal);
                    })
                    .Build());
            _ownsProducer = true;
        }
    }

    public async Task<IReadOnlyCollection<Guid>> PublishAsync(IReadOnlyCollection<Drug> drugs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(drugs);
        if (drugs.Count == 0) return [];
        if (IsDisposed)
        {
            _logger.LogWarning("PublishAsync вызван у освобождённого KafkaProducer — сообщения не отправлены");
            return [];
        }

        using var activity = DrugsEngineTelemetry.KafkaActivitySource.StartActivity("Kafka.PublishDrugs", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", Topic);
        activity?.SetTag("messaging.batch.message_count", drugs.Count);

        var delivered = new ConcurrentBag<Guid>();
        var producer = _producer.Value;

        foreach (var drug in drugs)
        {
            var id = drug.Id;
            try
            {
                // Формат согласован с DrugsEnginePythonService (Drug.from_json): PascalCase, Id обязателен.
                var payload = JsonSerializer.Serialize(new DrugMessage(
                    drug.Id, drug.Name, drug.Manufacturer, drug.CountryCodeId, drug.Form, drug.ActiveIngredient));
                var message = new Message<string, string>
                {
                    Key = id.ToString(),
                    Value = payload,
                    Headers = TraceHeaders(activity),
                };

                producer.Produce(Topic, message, report =>
                {
                    if (report.Error.IsError)
                    {
                        DrugsEngineTelemetry.KafkaProduceErrorsCounter.Add(1);
                        _logger.LogWarning("Kafka не доставила препарат {DrugId}: {Reason}", id, report.Error.Reason);
                    }
                    else
                    {
                        DrugsEngineTelemetry.KafkaProducedCounter.Add(1);
                        delivered.Add(id);
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Например, переполнена локальная очередь продюсера: препарат останется неопубликованным
                // и будет отправлен на следующем проходе.
                DrugsEngineTelemetry.KafkaProduceErrorsCounter.Add(1);
                _logger.LogError(ex, "Не удалось поставить в очередь Kafka препарат {DrugId}", id);
            }
        }

        // Flush блокирующий — ждём подтверждений вне потока запросов.
        await Task.Run(() => producer.Flush(TimeSpan.FromSeconds(20)), ct);

        var result = delivered.Distinct().ToList();
        if (result.Count < drugs.Count)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "not all messages delivered");
            _logger.LogWarning("Kafka подтвердила {Delivered} из {Total} сообщений — остальные будут отправлены повторно",
                result.Count, drugs.Count);
        }
        return result;
    }

    private static Headers TraceHeaders(Activity? activity)
    {
        var headers = new Headers();
        if (activity?.Id is { } traceParent)
        {
            headers.Add("traceparent", Encoding.UTF8.GetBytes(traceParent));
            if (!string.IsNullOrEmpty(activity.TraceStateString))
                headers.Add("tracestate", Encoding.UTF8.GetBytes(activity.TraceStateString));
        }
        return headers;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedState, 1) != 0) return;
        if (!_ownsProducer || !_producer.IsValueCreated) return;

        try
        {
            _producer.Value.Flush(TimeSpan.FromSeconds(10));
            _producer.Value.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ошибка при освобождении Kafka-продюсера");
        }
    }

    private sealed record DrugMessage(
        Guid Id, string Name, string Manufacturer, string? CountryCodeId, string? Form, string? ActiveIngredient);
}
