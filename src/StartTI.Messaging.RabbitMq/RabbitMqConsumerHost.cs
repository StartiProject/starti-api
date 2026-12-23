using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace StartTI.Messaging.RabbitMq;

/// <summary>
/// Liga cada <see cref="IMessageHandler"/> à sua fila (R-06.5): <c>ack</c> manual, <c>prefetch</c> 10 e confirmação só
/// depois que o handler terminou. Em falha, reenvia para a fila de retry da tentativa seguinte (com confirmação do broker)
/// e só então confirma a original; esgotadas as tentativas, vai para a DLQ com o erro no cabeçalho. Se o broker cai,
/// tenta conectar de novo.
/// </summary>
public sealed partial class RabbitMqConsumerHost(
    RabbitMqConnection connection,
    IServiceScopeFactory scopes,
    IEnumerable<HandlerRegistration> registrations,
    ILogger<RabbitMqConsumerHost> logger) : BackgroundService
{
    private const ushort Prefetch = 10;
    private const int ErrorHeaderMaxLength = 1000;
    private static readonly TimeSpan ReconnectWait = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queues = registrations.Select(r => r.Queue).ToList();
        if (queues.Count == 0)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var channel = await (await connection.GetAsync(stoppingToken).ConfigureAwait(false))
                    .CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                        stoppingToken).ConfigureAwait(false);
                await Topology.DeclareAsync(channel, connection.Options, Topology.Queues.Concat(queues), stoppingToken).ConfigureAwait(false);
                await channel.BasicQosAsync(0, Prefetch, global: false, stoppingToken).ConfigureAwait(false);

                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.ChannelShutdownAsync += (_, _) =>
                {
                    closed.TrySetResult();
                    return Task.CompletedTask;
                };

                foreach (var registration in registrations)
                {
                    var consumer = new AsyncEventingBasicConsumer(channel);
                    consumer.ReceivedAsync += (_, delivery) => OnReceivedAsync(channel, registration, delivery, stoppingToken);
                    await channel.BasicConsumeAsync(registration.Queue.Name, autoAck: false, consumer, stoppingToken).ConfigureAwait(false);
                }

                await closed.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                LogConnectionLost(logger, e);
            }

            await Task.Delay(ReconnectWait, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task OnReceivedAsync(IChannel channel, HandlerRegistration registration, BasicDeliverEventArgs delivery,
        CancellationToken stoppingToken)
    {
        var attempt = ReadAttempt(delivery.BasicProperties);
        IncomingMessage? message = null;
        try
        {
            message = Parse(delivery, attempt);
            await using var scope = scopes.CreateAsyncScope();
            var handler = (IMessageHandler)scope.ServiceProvider.GetRequiredService(registration.HandlerType);
            await handler.HandleAsync(message, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Desligando: sem ack, o broker entrega a mensagem de novo depois.
            return;
        }
        catch (Exception e)
        {
            await SendToRetryOrDeadLetterAsync(channel, registration.Queue, delivery, attempt, message is null, e, stoppingToken)
                .ConfigureAwait(false);
        }

        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken).ConfigureAwait(false);
    }

    private async Task SendToRetryOrDeadLetterAsync(IChannel channel, QueueDefinition queue, BasicDeliverEventArgs delivery,
        int attempt, bool unreadable, Exception error, CancellationToken cancellationToken)
    {
        var next = attempt + 1;
        var retries = connection.Options.EffectiveRetryDelays.Count;
        // Mensagem que nem dá para ler não melhora com o tempo: vai direto para a DLQ.
        var deadLetter = unreadable || next > retries;
        var target = deadLetter ? queue.DeadLetterQueue : queue.RetryQueue(next);

        var headers = new Dictionary<string, object?>(delivery.BasicProperties.Headers ?? new Dictionary<string, object?>())
        {
            [MessageHeaders.Attempt] = next,
        };
        if (deadLetter)
            headers[MessageHeaders.Error] = Truncate($"{error.GetType().Name}: {error.Message}");

        var properties = new BasicProperties(delivery.BasicProperties) { Headers = headers };
        // Se este reenvio falhar, a exceção sobe sem ack: o canal cai e o broker entrega a original de novo.
        await channel.BasicPublishAsync(string.Empty, target, mandatory: true, properties, delivery.Body, cancellationToken)
            .ConfigureAwait(false);

        if (deadLetter)
            LogDeadLettered(logger, delivery.BasicProperties.MessageId, queue.Name, next, error);
        else
            LogRetrying(logger, delivery.BasicProperties.MessageId, queue.Name, next, error);
    }

    private static IncomingMessage Parse(BasicDeliverEventArgs delivery, int attempt)
    {
        using var envelope = JsonDocument.Parse(delivery.Body);
        var root = envelope.RootElement;
        return new IncomingMessage(
            root.GetProperty("messageId").GetGuid(),
            root.GetProperty("type").GetString() ?? throw new JsonException("Mensagem sem tipo."),
            root.GetProperty("occurredAt").GetDateTimeOffset(),
            attempt,
            root.GetProperty("data").Clone());
    }

    private static int ReadAttempt(IReadOnlyBasicProperties properties) =>
        properties.Headers is { } headers && headers.TryGetValue(MessageHeaders.Attempt, out var value) ? value switch
        {
            int i => i,
            long l => (int)l,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            _ => 0,
        } : 0;

    private static string Truncate(string text) => text.Length > ErrorHeaderMaxLength ? text[..ErrorHeaderMaxLength] : text;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mensagem {MessageId} da fila {Queue} falhou; tentativa {Attempt} vai para o retry")]
    private static partial void LogRetrying(ILogger logger, string? messageId, string queue, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mensagem {MessageId} da fila {Queue} foi para a DLQ depois de {Attempt} falhas")]
    private static partial void LogDeadLettered(ILogger logger, string? messageId, string queue, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conexão com o RabbitMQ caiu; tentando de novo")]
    private static partial void LogConnectionLost(ILogger logger, Exception exception);
}

/// <summary>Qual handler atende qual fila. Criado por <see cref="DependencyInjection.AddMessageHandler{THandler}"/>.</summary>
public sealed record HandlerRegistration(QueueDefinition Queue, Type HandlerType);
