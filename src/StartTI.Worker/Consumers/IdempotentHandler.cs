using Microsoft.EntityFrameworkCore;
using StartTI.Application.Events;
using StartTI.Messaging.RabbitMq;

namespace StartTI.Worker.Consumers;

/// <summary>
/// Base dos consumidores com inbox (R-06.4). Mensagem já processada é confirmada sem efeito. O
/// <see cref="ProcessAsync"/> chama <see cref="IInbox.Record"/> e grava junto com o seu efeito; se duas entregas da
/// mesma mensagem correrem ao mesmo tempo, a segunda bate na chave da inbox e também termina sem efeito.
/// </summary>
public abstract class IdempotentHandler(IInbox inbox) : IMessageHandler
{
    public abstract QueueDefinition Queue { get; }

    /// <summary>Nome do consumidor na inbox. Por padrão, a fila.</summary>
    protected virtual string Consumer => Queue.Name;

    protected IInbox Inbox => inbox;

    public async Task HandleAsync(IncomingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (await inbox.HasProcessedAsync(message.MessageId, Consumer, cancellationToken).ConfigureAwait(false))
            return;

        try
        {
            await ProcessAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            if (await inbox.HasProcessedAsync(message.MessageId, Consumer, cancellationToken).ConfigureAwait(false))
                return;
            throw;
        }
    }

    /// <summary>O efeito da mensagem. Deve chamar <c>Inbox.Record(message.MessageId, Consumer)</c> antes de gravar.</summary>
    protected abstract Task ProcessAsync(IncomingMessage message, CancellationToken cancellationToken);

    protected void RecordInInbox(IncomingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        inbox.Record(message.MessageId, Consumer);
    }
}
