namespace StartTI.Persistence.Outbox;

/// <summary>Uma mensagem que um consumidor já processou. A chave é o par mensagem e consumidor.</summary>
public sealed class InboxMessage
{
    public const int ConsumerMaxLength = 100;

    private InboxMessage() { }

    public InboxMessage(Guid messageId, string consumer, DateTimeOffset processedAt)
    {
        MessageId = messageId;
        Consumer = consumer;
        ProcessedAt = processedAt;
    }

    public Guid MessageId { get; private set; }

    public string Consumer { get; private set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; private set; }
}
