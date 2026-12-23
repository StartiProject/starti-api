namespace StartTI.Persistence.Outbox;

/// <summary>
/// Um evento de integração esperando para sair (ADR 0018). O <see cref="Id"/> vira o <c>messageId</c> da mensagem no
/// RabbitMQ, e é por ele que a inbox de quem consome reconhece uma repetição.
/// </summary>
public sealed class OutboxMessage
{
    public const int TypeMaxLength = 100;
    public const int ErrorMaxLength = 2000;

    private OutboxMessage() { }

    public OutboxMessage(string type, string payload, DateTimeOffset occurredAt)
    {
        Type = type;
        Payload = payload;
        OccurredAt = occurredAt;
        NextAttemptAt = occurredAt;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Type { get; private set; } = string.Empty;

    /// <summary>Os dados do evento em JSON (camelCase), sem o envelope.</summary>
    public string Payload { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>Quando o relay pode tentar de novo depois de uma falha (espera crescente).</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    public void MarkSent(DateTimeOffset now) => SentAt = now;

    public void MarkFailed(string error, DateTimeOffset now, TimeSpan wait)
    {
        Attempts++;
        LastError = error.Length > ErrorMaxLength ? error[..ErrorMaxLength] : error;
        NextAttemptAt = now + wait;
    }
}
