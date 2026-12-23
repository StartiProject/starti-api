using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace StartTI.Messaging.RabbitMq;

/// <summary>
/// Uma conexão por processo, aberta só quando precisa. Se o broker está fora, a abertura falha e a próxima chamada
/// tenta de novo; depois de aberta, o próprio cliente reconecta sozinho.
/// </summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;

    public RabbitMqOptions Options => options.Value;

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (connection is { IsOpen: true })
            return connection;

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connection is { IsOpen: true })
                return connection;

            if (connection is not null)
                await connection.DisposeAsync().ConfigureAwait(false);

            var settings = options.Value;
            var factory = new ConnectionFactory
            {
                HostName = settings.Host,
                Port = settings.Port,
                VirtualHost = settings.VirtualHost,
                UserName = settings.Username,
                Password = settings.Password,
                AutomaticRecoveryEnabled = true,
                ClientProvidedName = "startti-worker",
            };
            connection = await factory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is not null)
            await connection.DisposeAsync().ConfigureAwait(false);
        gate.Dispose();
    }
}
