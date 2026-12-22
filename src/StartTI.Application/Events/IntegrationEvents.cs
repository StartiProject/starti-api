namespace StartTI.Application.Events;

/// <summary>
/// Evento que sai do processo da API pela outbox (ADR 0018). Leva só ids e versões, nunca dado pessoal nem segredo:
/// quem consome lê o resto do banco.
/// </summary>
public interface IIntegrationEvent
{
    /// <summary>Nome e versão do contrato, que também é a routing key no RabbitMQ (ex.: <c>diagnostico.concluido.v1</c>).</summary>
    string Type { get; }
}

/// <summary>Grava eventos de integração na mesma transação do caso de uso; o Worker os publica depois.</summary>
public interface IOutbox
{
    void Add(IIntegrationEvent integrationEvent);
}

/// <summary>Um diagnóstico foi concluído: o consumidor da recomendação calcula as trilhas (US-23).</summary>
public sealed record DiagnosticoConcluido(Guid DiagnosticId, Guid UserId, string QuestionnaireVersion) : IIntegrationEvent
{
    public const string TypeName = "diagnostico.concluido.v1";

    public string Type => TypeName;
}

/// <summary>
/// Inbox de quem consome (R-06.4): a mesma mensagem (<c>messageId</c>) só tem efeito uma vez por consumidor. O registro
/// entra no mesmo SaveChanges do efeito, então os dois ficam gravados ou nenhum.
/// </summary>
public interface IInbox
{
    Task<bool> HasProcessedAsync(Guid messageId, string consumer, CancellationToken cancellationToken);

    void Record(Guid messageId, string consumer);
}

/// <summary>Uma pessoa pediu a recuperação de senha (US-30). Só ids: o token é gerado por quem envia o e-mail.</summary>
public sealed record RecuperacaoDeSenhaSolicitada(Guid RequestId, Guid UserId) : IIntegrationEvent
{
    public const string TypeName = "recuperacao-de-senha.solicitada.v1";

    public string Type => TypeName;
}
