using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StartTI.Application.Abstractions;
using StartTI.Application.Events;
using StartTI.Messaging.RabbitMq;
using StartTI.Worker.Outbox;

namespace StartTI.Worker.Tests;

/// <summary>R-06.2 e R-06.3: o relay publica a outbox com confirmação e não perde o evento se o broker cair.</summary>
[Collection(WorkerTestGroup.Name)]
public sealed class OutboxRelayTests(WorkerFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<Guid> RecordEvent(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var diagnosticId = Guid.CreateVersion7();
        scope.ServiceProvider.GetRequiredService<IOutbox>()
            .Add(new DiagnosticoConcluido(diagnosticId, Guid.CreateVersion7(), "diagnostico-v1"));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);
        return diagnosticId;
    }

    [Fact]
    public async Task Publishes_a_pending_event_within_five_seconds_and_marks_it_sent()
    {
        await using var services = fixture.Services(new Dictionary<string, string?>());
        var diagnosticId = await RecordEvent(services);
        var relay = services.GetRequiredService<OutboxRelay>();

        await relay.StartAsync(default);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (await fixture.Scalar<long>("select count(*) from outbox_messages where sent_at is null") > 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "O evento não saiu em 5 segundos.");
                await Task.Delay(100);
            }
        }
        finally
        {
            await relay.StopAsync(default);
        }

        await using var broker = await Broker.ConnectAsync(fixture);
        var delivered = await broker.GetAsync(Topology.Recommendation.Name);
        Assert.NotNull(delivered);
        var messageId = await fixture.Scalar<Guid>("select id from outbox_messages");
        Assert.Equal(messageId.ToString(), delivered.BasicProperties.MessageId);
        Assert.Equal(DiagnosticoConcluido.TypeName, delivered.BasicProperties.Type);
        Assert.Equal(DiagnosticoConcluido.TypeName, delivered.RoutingKey);

        using var envelope = JsonDocument.Parse(Encoding.UTF8.GetString(delivered.Body.Span));
        Assert.Equal(messageId, envelope.RootElement.GetProperty("messageId").GetGuid());
        Assert.Equal(diagnosticId, envelope.RootElement.GetProperty("data").GetProperty("diagnosticId").GetGuid());
        Assert.Null(await broker.GetAsync(Topology.Recommendation.Name));
    }

    [Fact]
    public async Task Keeps_the_event_when_the_broker_is_down_and_sends_it_once_it_is_back()
    {
        // Broker "fora do ar": uma porta onde nada responde.
        await using (var offline = fixture.Services(new Dictionary<string, string?> { ["RabbitMq:Port"] = "1" }))
        {
            await RecordEvent(offline);
            Assert.Equal(0, await offline.GetRequiredService<OutboxRelay>().RelayOnceAsync(default));
        }

        Assert.Equal(1L, await fixture.Scalar<long>("select count(*) from outbox_messages where sent_at is null and attempts = 1"));
        Assert.False(string.IsNullOrEmpty(await fixture.Scalar<string>("select last_error from outbox_messages")));
        Assert.True(await fixture.Scalar<bool>("select next_attempt_at > now() from outbox_messages"), "Espera antes da nova tentativa.");

        // O broker voltou e a espera passou.
        await fixture.Execute("update outbox_messages set next_attempt_at = now() - interval '1 second'");
        await using var online = fixture.Services(new Dictionary<string, string?>());
        Assert.Equal(1, await online.GetRequiredService<OutboxRelay>().RelayOnceAsync(default));

        Assert.Equal(0L, await fixture.Scalar<long>("select count(*) from outbox_messages where sent_at is null"));
        await using var broker = await Broker.ConnectAsync(fixture);
        Assert.NotNull(await broker.GetAsync(Topology.Recommendation.Name));
    }

    [Fact]
    public async Task Waits_longer_after_each_failure_up_to_the_ceiling()
    {
        var max = TimeSpan.FromSeconds(30);
        Assert.Equal(TimeSpan.FromSeconds(1), OutboxRelay.Backoff(1, max));
        Assert.Equal(TimeSpan.FromSeconds(2), OutboxRelay.Backoff(2, max));
        Assert.Equal(TimeSpan.FromSeconds(16), OutboxRelay.Backoff(5, max));
        Assert.Equal(max, OutboxRelay.Backoff(20, max));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Two_relays_never_publish_the_same_event()
    {
        await using var services = fixture.Services(new Dictionary<string, string?>());
        for (var i = 0; i < 20; i++)
            await RecordEvent(services);

        await using var other = fixture.Services(new Dictionary<string, string?>());
        var results = await Task.WhenAll(
            services.GetRequiredService<OutboxRelay>().RelayOnceAsync(default),
            other.GetRequiredService<OutboxRelay>().RelayOnceAsync(default));

        Assert.Equal(20, results.Sum());
        await using var broker = await Broker.ConnectAsync(fixture);
        var ids = new HashSet<string>();
        while (await broker.GetAsync(Topology.Recommendation.Name) is { } message)
            Assert.True(ids.Add(message.BasicProperties.MessageId!), "Mensagem repetida.");
        Assert.Equal(20, ids.Count);
    }
}
