using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StartTI.Application.Abstractions;
using StartTI.Application.Events;
using StartTI.Messaging.RabbitMq;
using StartTI.Worker.Consumers;

namespace StartTI.Worker.Tests;

/// <summary>R-06.4 e R-06.5 com RabbitMQ e Postgres reais: inbox, retry com espera e DLQ.</summary>
[Collection(WorkerTestGroup.Name)]
public sealed class ConsumerTests(WorkerFixture fixture) : IAsyncLifetime
{
    private static readonly QueueDefinition TestQueue = new("teste.consumidor", "teste.evento.*");

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        await using var broker = await Broker.ConnectAsync(fixture);
        foreach (var name in new[] { TestQueue.Name, TestQueue.DeadLetterQueue, TestQueue.RetryQueue(1), TestQueue.RetryQueue(2), TestQueue.RetryQueue(3) })
            await broker.PurgeAsync(name);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Conta as chamadas e falha nas primeiras <see cref="FailuresLeft"/>.</summary>
    public sealed class Probe
    {
        private int calls;
        private int effects;

        public int FailuresLeft { get; set; }

        public int Calls => calls;

        public int Effects => effects;

        public void Called() => Interlocked.Increment(ref calls);

        public void Applied() => Interlocked.Increment(ref effects);
    }

    public sealed class TestHandler(IInbox inbox, IUnitOfWork unitOfWork, Probe probe) : IdempotentHandler(inbox)
    {
        public override QueueDefinition Queue => TestQueue;

        protected override async Task ProcessAsync(IncomingMessage message, CancellationToken cancellationToken)
        {
            probe.Called();
            lock (probe)
            {
                if (probe.FailuresLeft > 0)
                {
                    probe.FailuresLeft--;
                    throw new InvalidOperationException("falha de teste");
                }
            }
            RecordInInbox(message);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            probe.Applied();
        }
    }

    private async Task<(ServiceProvider Services, Probe Probe, IHostedService Host)> StartConsumer(int failures)
    {
        var services = fixture.Services(new Dictionary<string, string?>(), (s, _) => s.AddSingleton(new Probe { FailuresLeft = failures }).AddMessageHandler<TestHandler>(TestQueue));
        var host = services.GetServices<IHostedService>().OfType<RabbitMqConsumerHost>().Single();
        await host.StartAsync(default);
        return (services, services.GetRequiredService<Probe>(), host);
    }

    /// <summary>Publica até a fila do teste existir (o consumidor a declara ao conectar).</summary>
    private static async Task Publish(ServiceProvider services, Guid messageId)
    {
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            messageId,
            type = "teste.evento.v1",
            occurredAt = DateTimeOffset.UtcNow,
            data = new { valor = 1 },
        }, JsonSerializerOptions.Web));
        var publisher = services.GetRequiredService<IMessagePublisher>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                await publisher.PublishAsync(new OutgoingMessage(messageId, "teste.evento.v1", DateTimeOffset.UtcNow, body), default);
                return;
            }
            catch (Exception) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }
        }
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Esperou demais: {what}.");
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task A_repeated_message_has_effect_only_once()
    {
        var (services, probe, host) = await StartConsumer(failures: 0);
        await using var _ = services;
        var messageId = Guid.CreateVersion7();

        await Publish(services, messageId);
        await Until(() => Task.FromResult(probe.Effects == 1), "primeira entrega");
        await Publish(services, messageId);
        await Publish(services, messageId);
        await Until(async () => (await fixture.Scalar<long>("select count(*) from inbox_messages")) == 1 && probe.Effects == 1
            && await QueueIsEmpty(TestQueue.Name), "repetições confirmadas");
        await Task.Delay(300);
        await host.StopAsync(default);

        Assert.Equal(1, probe.Effects);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task A_failure_is_retried_and_then_succeeds()
    {
        var (services, probe, host) = await StartConsumer(failures: 2);
        await using var _ = services;

        await Publish(services, Guid.CreateVersion7());
        await Until(() => Task.FromResult(probe.Effects == 1), "sucesso na terceira tentativa");
        await host.StopAsync(default);

        Assert.Equal(3, probe.Calls);
        await using var broker = await Broker.ConnectAsync(fixture);
        Assert.Null(await broker.GetAsync(TestQueue.DeadLetterQueue));
    }

    [Fact]
    public async Task Three_retries_that_fail_send_the_message_to_the_dead_letter_queue_with_the_error()
    {
        var (services, probe, host) = await StartConsumer(failures: int.MaxValue);
        await using var _ = services;
        var messageId = Guid.CreateVersion7();

        await Publish(services, messageId);
        await using var broker = await Broker.ConnectAsync(fixture);
        RabbitMQ.Client.BasicGetResult? dead = null;
        await Until(async () => (dead = await broker.GetAsync(TestQueue.DeadLetterQueue)) is not null, "mensagem na DLQ");
        await host.StopAsync(default);

        Assert.Equal(4, probe.Calls); // a entrega original e 3 tentativas
        Assert.Equal(0, probe.Effects);
        Assert.Equal(messageId.ToString(), dead!.BasicProperties.MessageId);
        Assert.Equal(4, Convert.ToInt32(dead.BasicProperties.Headers![MessageHeaders.Attempt], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("falha de teste", Encoding.UTF8.GetString((byte[])dead.BasicProperties.Headers[MessageHeaders.Error]!), StringComparison.Ordinal);
        Assert.Equal(0L, await fixture.Scalar<long>("select count(*) from inbox_messages"));
    }

    [Fact]
    public async Task An_unreadable_message_goes_straight_to_the_dead_letter_queue()
    {
        var (services, probe, host) = await StartConsumer(failures: 0);
        await using var _ = services;
        await Publish(services, Guid.CreateVersion7()); // garante a fila
        await Until(() => Task.FromResult(probe.Effects == 1), "mensagem válida");

        await using var broker = await Broker.ConnectAsync(fixture);
        await broker.PublishRawAsync(TestQueue.Name, "isto não é json"u8.ToArray());
        RabbitMQ.Client.BasicGetResult? dead = null;
        await Until(async () => (dead = await broker.GetAsync(TestQueue.DeadLetterQueue)) is not null, "mensagem ilegível na DLQ");
        await host.StopAsync(default);

        Assert.Equal(1, probe.Calls);
    }

    private async Task<bool> QueueIsEmpty(string queue)
    {
        await using var broker = await Broker.ConnectAsync(fixture);
        return await broker.CountAsync(queue) == 0;
    }
}
