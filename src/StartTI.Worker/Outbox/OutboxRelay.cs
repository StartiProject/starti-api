using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using StartTI.Persistence.Outbox;

namespace StartTI.Worker.Outbox;

/// <summary>
/// Publica os eventos pendentes da outbox no RabbitMQ (R-06.2). Cada lote roda numa transação com
/// <c>FOR UPDATE SKIP LOCKED</c>: dois Workers nunca publicam o mesmo evento ao mesmo tempo. Se o broker não confirma,
/// o evento continua na outbox com espera crescente (R-06.3). A entrega é pelo menos uma vez: quem consome usa a inbox.
/// </summary>
public sealed partial class OutboxRelay(
    IServiceScopeFactory scopes,
    IMessagePublisher publisher,
    TimeProvider timeProvider,
    IOptions<OutboxRelayOptions> options,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.PollInterval, timeProvider);
        do
        {
            try
            {
                await RelayOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Banco fora do ar, por exemplo: o próximo ciclo tenta de novo.
                LogCycleFailed(logger, e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Um ciclo do relay. Devolve quantos eventos foram confirmados pelo broker.</summary>
    public async Task<int> RelayOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = options.Value;
        var now = timeProvider.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var pending = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE sent_at IS NULL AND next_attempt_at <= {now}
                ORDER BY occurred_at
                LIMIT {settings.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var sent = 0;
        foreach (var message in pending)
        {
            try
            {
                await publisher.PublishAsync(ToOutgoing(message), cancellationToken).ConfigureAwait(false);
                message.MarkSent(timeProvider.GetUtcNow());
                sent++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var wait = Backoff(message.Attempts + 1, settings.MaxBackoff);
                message.MarkFailed($"{e.GetType().Name}: {e.Message}", timeProvider.GetUtcNow(), wait);
                LogPublishFailed(logger, message.Id, message.Type, message.Attempts, wait);
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return sent;
    }

    /// <summary>1 s, 2 s, 4 s… até o teto.</summary>
    internal static TimeSpan Backoff(int attempt, TimeSpan max)
    {
        var seconds = Math.Pow(2, Math.Min(attempt - 1, 16));
        return TimeSpan.FromSeconds(Math.Min(seconds, max.TotalSeconds));
    }

    /// <summary>Envelope da mensagem: o id (que a inbox usa), o tipo, a data e os dados do evento.</summary>
    internal static OutgoingMessage ToOutgoing(OutboxMessage message)
    {
        var envelope = new JsonObject
        {
            ["messageId"] = message.Id,
            ["type"] = message.Type,
            ["occurredAt"] = message.OccurredAt,
            ["data"] = JsonNode.Parse(message.Payload),
        };
        var body = Encoding.UTF8.GetBytes(envelope.ToJsonString(JsonSerializerOptions.Web));
        return new OutgoingMessage(message.Id, message.Type, message.OccurredAt, body);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Evento {MessageId} ({Type}) não saiu na tentativa {Attempt}; nova tentativa em {Wait}")]
    private static partial void LogPublishFailed(ILogger logger, Guid messageId, string type, int attempt, TimeSpan wait);

    [LoggerMessage(Level = LogLevel.Error, Message = "Ciclo do relay da outbox falhou")]
    private static partial void LogCycleFailed(ILogger logger, Exception exception);
}
