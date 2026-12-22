using System.Text.Json;

namespace StartTI.Messaging.RabbitMq;

/// <summary>Uma mensagem recebida: o envelope publicado pelo relay da outbox.</summary>
public sealed record IncomingMessage(Guid MessageId, string Type, DateTimeOffset OccurredAt, int Attempt, JsonElement Data)
{
    public T DataAs<T>() => Data.Deserialize<T>(JsonSerializerOptions.Web)
        ?? throw new JsonException($"A mensagem {MessageId} veio sem dados.");
}

/// <summary>
/// Um consumidor de uma fila. É resolvido num escopo novo de DI para cada mensagem. Voltar normalmente confirma a
/// mensagem; lançar exceção manda para o retry e, depois da última tentativa, para a DLQ.
/// </summary>
public interface IMessageHandler
{
    QueueDefinition Queue { get; }

    Task HandleAsync(IncomingMessage message, CancellationToken cancellationToken);
}

/// <summary>Cabeçalhos que o consumidor acrescenta nas mensagens que reenvia.</summary>
public static class MessageHeaders
{
    /// <summary>Quantas vezes a mensagem já falhou (0 na primeira entrega).</summary>
    public const string Attempt = "x-attempt";

    /// <summary>O último erro, na mensagem que foi para a DLQ.</summary>
    public const string Error = "x-error";
}
