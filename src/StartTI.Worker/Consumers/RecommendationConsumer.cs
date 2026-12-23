using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Application.Recommendations;
using StartTI.Domain.Common;
using StartTI.Messaging.RabbitMq;

namespace StartTI.Worker.Consumers;

/// <summary>
/// Recebe <c>diagnostico.concluido.v1</c> e calcula as trilhas (US-23). A inbox e a recomendação entram no mesmo
/// SaveChanges do caso de uso: ou os dois ficam gravados, ou nenhum, e o retry tenta de novo.
/// </summary>
public sealed class RecommendationConsumer(IInbox inbox, IRequestHandler<RecommendTrails, Result> recommendTrails)
    : IdempotentHandler(inbox)
{
    public override QueueDefinition Queue => Topology.Recommendation;

    protected override async Task ProcessAsync(IncomingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var concluded = message.DataAs<DiagnosticoConcluido>();

        RecordInInbox(message);
        var result = await recommendTrails.Handle(new RecommendTrails(concluded.DiagnosticId, concluded.UserId), cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Recomendação do diagnóstico {concluded.DiagnosticId} falhou: {result.Error.Code}.");
    }
}
