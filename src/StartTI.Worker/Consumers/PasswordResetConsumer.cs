using StartTI.Application.Abstractions;
using StartTI.Application.Auth;
using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Domain.Common;
using StartTI.Messaging.RabbitMq;

namespace StartTI.Worker.Consumers;

/// <summary>
/// Recebe <c>recuperacao-de-senha.solicitada.v1</c> e envia o e-mail com o link (US-30). O SMTP não entra numa transação
/// do banco: a inbox só é gravada depois que o e-mail saiu. Se a gravação da inbox falhar depois do envio, a pessoa pode
/// receber dois e-mails, e só o link do último vale (ADR 0018).
/// </summary>
public sealed class PasswordResetConsumer(IInbox inbox, IRequestHandler<SendPasswordResetEmail, Result> sendEmail, IUnitOfWork unitOfWork)
    : IdempotentHandler(inbox)
{
    public override QueueDefinition Queue => Topology.PasswordReset;

    protected override async Task ProcessAsync(IncomingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var requested = message.DataAs<RecuperacaoDeSenhaSolicitada>();

        var result = await sendEmail.Handle(new SendPasswordResetEmail(requested.RequestId, requested.UserId), cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"E-mail do pedido {requested.RequestId} falhou: {result.Error.Code}.");

        RecordInInbox(message);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
