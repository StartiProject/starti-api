using RabbitMQ.Client;

namespace StartTI.Messaging.RabbitMq;

/// <summary>Uma fila de um consumidor e o padrão de routing key que ela recebe da exchange de eventos.</summary>
public sealed record QueueDefinition(string Name, string BindingKey)
{
    public string RetryQueue(int attempt) => $"{Name}.retry.{attempt}";

    public string DeadLetterQueue => $"{Name}.dlq";
}

/// <summary>
/// Exchange e filas do StartTI (ADR 0018). Cada fila tem as suas filas de retry (uma por tentativa, com TTL que
/// devolve à fila principal) e a sua DLQ. Declarar é idempotente: quem publica e quem consome declaram tudo ao
/// conectar, então o broker nunca recebe uma mensagem sem fila para ela.
/// </summary>
public static class Topology
{
    public const string EventsExchange = "startti.events";

    public static readonly QueueDefinition Recommendation =
        new("recomendacao.diagnostico-concluido", "diagnostico.concluido.*");

    public static readonly QueueDefinition PasswordReset =
        new("conta.recuperacao-de-senha", "recuperacao-de-senha.solicitada.*");

    public static IReadOnlyList<QueueDefinition> Queues { get; } = [Recommendation, PasswordReset];

    internal static async Task DeclareAsync(IChannel channel, RabbitMqOptions options, IEnumerable<QueueDefinition> queues,
        CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Topic, durable: true, autoDelete: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var delays = options.EffectiveRetryDelays;
        foreach (var queue in queues.Distinct())
        {
            await channel.QueueDeclareAsync(queue.Name, durable: true, exclusive: false, autoDelete: false,
                arguments: Quorum(), cancellationToken: cancellationToken).ConfigureAwait(false);
            await channel.QueueBindAsync(queue.Name, options.Exchange, queue.BindingKey,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            // Retry: ninguém consome; vencido o TTL, a mensagem volta à fila principal pela exchange padrão.
            for (var attempt = 1; attempt <= delays.Count; attempt++)
            {
                var retry = Quorum();
                retry["x-message-ttl"] = (long)delays[attempt - 1].TotalMilliseconds;
                retry["x-dead-letter-exchange"] = string.Empty;
                retry["x-dead-letter-routing-key"] = queue.Name;
                await channel.QueueDeclareAsync(queue.RetryQueue(attempt), durable: true, exclusive: false, autoDelete: false,
                    arguments: retry, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            await channel.QueueDeclareAsync(queue.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false,
                arguments: Quorum(), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Fila quorum: replicada e durável, o tipo recomendado pelo RabbitMQ 4 para dados que não podem se perder.</summary>
    private static Dictionary<string, object?> Quorum() => new() { ["x-queue-type"] = "quorum" };
}
