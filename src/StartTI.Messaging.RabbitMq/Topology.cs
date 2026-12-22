using RabbitMQ.Client;

namespace StartTI.Messaging.RabbitMq;

/// <summary>Uma fila de um consumidor e o padrão de routing key que ela recebe da exchange de eventos.</summary>
public sealed record QueueDefinition(string Name, string BindingKey);

/// <summary>
/// Exchange e filas do StartTI (ADR 0018). Declarar é idempotente: o Worker declara tudo ao conectar, então o broker
/// nunca recebe uma mensagem sem fila para ela.
/// </summary>
public static class Topology
{
    public const string EventsExchange = "startti.events";

    public static readonly QueueDefinition Recommendation =
        new("recomendacao.diagnostico-concluido", "diagnostico.concluido.*");

    public static readonly QueueDefinition PasswordReset =
        new("conta.recuperacao-de-senha", "recuperacao-de-senha.solicitada.*");

    public static IReadOnlyList<QueueDefinition> Queues { get; } = [Recommendation, PasswordReset];

    internal static async Task DeclareAsync(IChannel channel, string exchange, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        foreach (var queue in Queues)
        {
            await channel.QueueDeclareAsync(queue.Name, durable: true, exclusive: false, autoDelete: false,
                arguments: QuorumQueue, cancellationToken: cancellationToken).ConfigureAwait(false);
            await channel.QueueBindAsync(queue.Name, exchange, queue.BindingKey,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Fila quorum: replicada e durável, o tipo recomendado pelo RabbitMQ 4 para dados que não podem se perder.</summary>
    private static readonly Dictionary<string, object?> QuorumQueue = new() { ["x-queue-type"] = "quorum" };
}
