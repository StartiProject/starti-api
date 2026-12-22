using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace StartTI.Messaging.RabbitMq;

/// <summary>Uma mensagem pronta para sair: o corpo já é o envelope em JSON.</summary>
public sealed record OutgoingMessage(Guid MessageId, string Type, DateTimeOffset OccurredAt, ReadOnlyMemory<byte> Body);

public interface IMessagePublisher
{
    /// <summary>Só volta depois que o broker confirmou a mensagem (publisher confirms). Se não confirmar, lança.</summary>
    Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Publica na exchange de eventos com confirmação do broker e <c>mandatory</c>: uma mensagem sem fila também falha,
/// em vez de sumir. A routing key é o tipo do evento (<c>diagnostico.concluido.v1</c>).
/// </summary>
public sealed class RabbitMqPublisher(RabbitMqConnection connection) : IMessagePublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IChannel? channel;

    public async Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var open = await OpenChannelAsync(cancellationToken).ConfigureAwait(false);
            var properties = new BasicProperties
            {
                MessageId = message.MessageId.ToString(),
                Type = message.Type,
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds()),
            };
            await open.BasicPublishAsync(connection.Options.Exchange, message.Type, mandatory: true, properties,
                message.Body, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Um canal que falhou não é reaproveitado: a próxima publicação abre outro.
            await CloseChannelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<IChannel> OpenChannelAsync(CancellationToken cancellationToken)
    {
        if (channel is { IsOpen: true })
            return channel;

        await CloseChannelAsync().ConfigureAwait(false);
        var open = await (await connection.GetAsync(cancellationToken).ConfigureAwait(false))
            .CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                cancellationToken).ConfigureAwait(false);
        await Topology.DeclareAsync(open, connection.Options, Topology.Queues, cancellationToken).ConfigureAwait(false);
        channel = open;
        return open;
    }

    private async Task CloseChannelAsync()
    {
        if (channel is null)
            return;
        try
        {
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch (AlreadyClosedException)
        {
            // Canal já quebrado: não há o que fechar.
        }
        channel = null;
    }

    public async ValueTask DisposeAsync()
    {
        await CloseChannelAsync().ConfigureAwait(false);
        gate.Dispose();
    }
}
