using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace StartTI.Worker.Tests;

/// <summary>Um cliente direto do broker, só para o teste ler e limpar filas.</summary>
public sealed class Broker : IAsyncDisposable
{
    private readonly IConnection connection;
    private readonly IChannel channel;

    private Broker(IConnection connection, IChannel channel)
    {
        this.connection = connection;
        this.channel = channel;
    }

    public static async Task<Broker> ConnectAsync(WorkerFixture fixture)
    {
        var factory = new ConnectionFactory
        {
            HostName = fixture.BrokerHost,
            Port = fixture.BrokerPort,
            UserName = WorkerFixture.BrokerUser,
            Password = WorkerFixture.BrokerPassword,
        };
        var connection = await factory.CreateConnectionAsync();
        return new Broker(connection, await connection.CreateChannelAsync());
    }

    public async Task<BasicGetResult?> GetAsync(string queue) => await channel.BasicGetAsync(queue, autoAck: true);

    public async Task<uint> CountAsync(string queue) => await channel.MessageCountAsync(queue);

    /// <summary>Põe bytes quaisquer direto na fila, como faria um publicador com defeito.</summary>
    public async Task PublishRawAsync(string queue, byte[] body) =>
        await channel.BasicPublishAsync(string.Empty, queue, body);

    public async Task PurgeAsync(string queue)
    {
        try
        {
            await channel.QueuePurgeAsync(queue);
        }
        catch (OperationInterruptedException)
        {
            // A fila ainda não existe: o Worker a declara na primeira publicação.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await channel.DisposeAsync();
        await connection.DisposeAsync();
    }
}
