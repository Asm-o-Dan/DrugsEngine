using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Application.Interfaces;
using Confluent.Kafka;
using Domain.Entities;
using Infrastructure.Configuration;
using Infrastructure.Kafka;
using Infrastructure.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Domain.Tests.Infrastructure;

public class KafkaProducerTest
{
    private readonly Mock<ILogger<KafkaProducer>> _loggerMock = new();
    private readonly Mock<IProducer<string, string>> _mockProducer = new();

    private static IOptions<KafkaOptions> Options(string? topic = null, string? bootstrapServers = null)
    {
        var options = new KafkaOptions();
        if (topic != null) options.Topic = topic;
        if (bootstrapServers != null) options.BootstrapServers = bootstrapServers;
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    private KafkaProducer CreateProducer(string? topic = null) =>
        new(Options(topic), _loggerMock.Object, _mockProducer.Object);

    private static Drug NewDrug(string name = "Paracetamol 500mg") =>
        new(name, "PharmaCorp", "MD", new Country("Moldova", "MD"));

    /// <summary>Мок-продюсер сразу «подтверждает» доставку; failIds — сообщения, которые брокер отклонит.</summary>
    private List<(string Topic, Message<string, string> Message)> CaptureProduce(ISet<string>? failIds = null)
    {
        var captured = new List<(string, Message<string, string>)>();
        _mockProducer
            .Setup(p => p.Produce(It.IsAny<string>(), It.IsAny<Message<string, string>>(),
                It.IsAny<Action<DeliveryReport<string, string>>>()))
            .Callback<string, Message<string, string>, Action<DeliveryReport<string, string>>>((topic, msg, handler) =>
            {
                captured.Add((topic, msg));
                var failed = failIds?.Contains(msg.Key) == true;
                handler(new DeliveryReport<string, string>
                {
                    Message = msg,
                    Error = failed ? new Error(ErrorCode.Local_MsgTimedOut) : new Error(ErrorCode.NoError),
                });
            });
        return captured;
    }

    [Fact]
    public void KafkaProducer_NullLogger_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new KafkaProducer(Options(), null!, _mockProducer.Object));
    }

    [Fact]
    public void KafkaProducer_NullOptions_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new KafkaProducer(null!, _loggerMock.Object, _mockProducer.Object));
    }

    [Fact]
    public void KafkaProducer_DefaultOptions_UseDrugsTopicAndKafka9092()
    {
        var producer = CreateProducer();

        Assert.Equal("drugs", producer.Topic);
        Assert.Equal("kafka:9092", producer.BootstrapServers);
    }

    [Fact]
    public void KafkaProducer_WhitespaceOptions_FallBackToDefaults()
    {
        var producer = new KafkaProducer(Options("   ", "   "), _loggerMock.Object, _mockProducer.Object);

        Assert.Equal("drugs", producer.Topic);
        Assert.Equal("kafka:9092", producer.BootstrapServers);
    }

    [Fact]
    public void KafkaProducer_TrimsWhitespaceFromConfiguredTopicAndBootstrapServers()
    {
        var producer = new KafkaProducer(Options("   trimmed-topic   ", "   localhost:9094   "),
            _loggerMock.Object, _mockProducer.Object);

        Assert.Equal("trimmed-topic", producer.Topic);
        Assert.Equal("localhost:9094", producer.BootstrapServers);
    }

    [Fact]
    public async Task PublishAsync_EmptyBatch_DoesNotProduce()
    {
        var producer = CreateProducer();

        var delivered = await producer.PublishAsync(Array.Empty<Drug>(), CancellationToken.None);

        Assert.Empty(delivered);
        _mockProducer.Verify(p => p.Produce(It.IsAny<string>(), It.IsAny<Message<string, string>>(),
            It.IsAny<Action<DeliveryReport<string, string>>>()), Times.Never);
    }

    [Fact]
    public async Task PublishAsync_SendsToConfiguredTopic_KeyedByDrugId_InPythonServiceFormat()
    {
        var captured = CaptureProduce();
        var producer = CreateProducer("event-stream-topic");
        var drug = NewDrug();

        var delivered = await producer.PublishAsync(new[] { drug }, CancellationToken.None);

        var (topic, message) = Assert.Single(captured);
        Assert.Equal("event-stream-topic", topic);
        Assert.Equal(drug.Id.ToString(), message.Key);
        using var json = JsonDocument.Parse(message.Value);
        Assert.Equal(drug.Id, json.RootElement.GetProperty("Id").GetGuid());
        Assert.Equal("Paracetamol 500mg", json.RootElement.GetProperty("Name").GetString());
        Assert.Equal("PharmaCorp", json.RootElement.GetProperty("Manufacturer").GetString());
        Assert.Equal(new[] { drug.Id }, delivered);
    }

    [Fact]
    public async Task PublishAsync_WithActiveTracing_AddsTraceparentHeader()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == DrugsEngineTelemetry.KafkaActivitySource.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var captured = CaptureProduce();
        var producer = CreateProducer();

        await producer.PublishAsync(new[] { NewDrug() }, CancellationToken.None);

        var headers = Assert.Single(captured).Message.Headers;
        Assert.True(headers.TryGetLastBytes("traceparent", out var traceParent));
        // W3C: version-traceid-spanid-flags
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$", Encoding.UTF8.GetString(traceParent));
    }

    [Fact]
    public async Task PublishAsync_ReturnsOnlyDeliveredIds()
    {
        var ok = NewDrug("Ибупрофен 200мг");
        var failed = NewDrug("Аспирин 500мг");
        CaptureProduce(new HashSet<string> { failed.Id.ToString() });
        var producer = CreateProducer();

        var delivered = await producer.PublishAsync(new[] { ok, failed }, CancellationToken.None);

        Assert.Equal(new[] { ok.Id }, delivered);
    }

    [Fact]
    public async Task PublishAsync_WhenProduceThrows_ContinuesWithOtherDrugsWithoutCrashing()
    {
        var bad = NewDrug("Аспирин 500мг");
        var good = NewDrug("Ибупрофен 200мг");
        _mockProducer
            .Setup(p => p.Produce(It.IsAny<string>(), It.IsAny<Message<string, string>>(),
                It.IsAny<Action<DeliveryReport<string, string>>>()))
            .Callback<string, Message<string, string>, Action<DeliveryReport<string, string>>>((_, msg, handler) =>
            {
                if (msg.Key == bad.Id.ToString())
                    throw new ProduceException<string, string>(new Error(ErrorCode.Local_QueueFull),
                        new DeliveryResult<string, string>());
                handler(new DeliveryReport<string, string> { Message = msg, Error = new Error(ErrorCode.NoError) });
            });
        var producer = CreateProducer();

        var delivered = await producer.PublishAsync(new[] { bad, good }, CancellationToken.None);

        Assert.Equal(new[] { good.Id }, delivered);
    }

    [Fact]
    public async Task PublishAsync_WhenDisposed_DoesNotProduce()
    {
        var producer = CreateProducer();
        producer.Dispose();

        var delivered = await producer.PublishAsync(new[] { NewDrug() }, CancellationToken.None);

        Assert.Empty(delivered);
        _mockProducer.Verify(p => p.Produce(It.IsAny<string>(), It.IsAny<Message<string, string>>(),
            It.IsAny<Action<DeliveryReport<string, string>>>()), Times.Never);
    }

    [Fact]
    public void Dispose_ExternalProducer_IsNotDisposedByKafkaProducer()
    {
        var producer = CreateProducer();

        producer.Dispose();

        _mockProducer.Verify(p => p.Dispose(), Times.Never);
    }

    [Fact]
    public void Dispose_CalledMultipleTimes_IsIdempotent()
    {
        var producer = CreateProducer();

        var exception = Record.Exception(() =>
        {
            producer.Dispose();
            producer.Dispose();
        });

        Assert.Null(exception);
        Assert.True(producer.IsDisposed);
    }

    [Fact]
    public void Dispose_ConcurrentInvocations_IsThreadSafe()
    {
        var producer = CreateProducer();

        var exception = Record.Exception(() => Parallel.For(0, 20, _ => producer.Dispose()));

        Assert.Null(exception);
        Assert.True(producer.IsDisposed);
    }

    [Fact]
    public void DependencyInjection_ResolvesKafkaProducer_AsSingleton_FromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "Kafka:Topic", "di-resolved-topic" },
                { "Kafka:BootstrapServers", "localhost:9093" },
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.Section));
        services.AddSingleton(_mockProducer.Object);
        services.AddSingleton<IKafkaProducer, KafkaProducer>();
        using var provider = services.BuildServiceProvider();

        var first = provider.GetRequiredService<IKafkaProducer>();
        var second = provider.GetRequiredService<IKafkaProducer>();

        Assert.Same(first, second);
        var concrete = Assert.IsType<KafkaProducer>(first);
        Assert.Equal("di-resolved-topic", concrete.Topic);
        Assert.Equal("localhost:9093", concrete.BootstrapServers);
    }
}
