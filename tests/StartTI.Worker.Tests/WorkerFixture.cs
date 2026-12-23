using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace StartTI.Worker.Tests;

/// <summary>Postgres (com as migrations da API) e RabbitMQ de verdade, em containers, para os testes da mensageria (R-06.6).</summary>
public sealed class WorkerFixture : IAsyncLifetime
{
    public const string BrokerUser = "startti";
    public const string BrokerPassword = "startti";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();

    private readonly RabbitMqContainer rabbit = new RabbitMqBuilder("rabbitmq:4-management")
        .WithUsername(BrokerUser)
        .WithPassword(BrokerPassword)
        .Build();

    /// <summary>Servidor SMTP de teste: guarda os e-mails e mostra numa API HTTP (porta 8025).</summary>
    private readonly IContainer mailpit = new ContainerBuilder("axllent/mailpit:v1.35")
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/livez")))
        .Build();

    public string ConnectionString => postgres.GetConnectionString();

    public int SmtpPort => mailpit.GetMappedPublicPort(1025);

    public Uri MailpitApi => new($"http://{mailpit.Hostname}:{mailpit.GetMappedPublicPort(8025)}/api/v1/");

    public string BrokerHost => rabbit.Hostname;

    public int BrokerPort => rabbit.GetMappedPublicPort(5672);

    public async Task InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync(), mailpit.StartAsync());
        await using var provider = Services(new Dictionary<string, string?>());
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await postgres.DisposeAsync();
        await rabbit.DisposeAsync();
        await mailpit.DisposeAsync();
    }

    /// <summary>Os serviços do Worker apontando para os containers. <paramref name="overrides"/> troca configurações.</summary>
    public ServiceProvider Services(IDictionary<string, string?> overrides, Action<IServiceCollection, IConfiguration>? configure = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ConnectionString,
            ["RabbitMq:Host"] = BrokerHost,
            ["RabbitMq:Port"] = BrokerPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RabbitMq:Username"] = BrokerUser,
            ["RabbitMq:Password"] = BrokerPassword,
            ["OutboxRelay:PollInterval"] = "00:00:00.200",
            ["Diagnostic:CurrentVersion"] = "diagnostico-v1",
            ["Recommendation:CurrentCatalogVersion"] = "trilhas-v1",
            ["App:PublicUrl"] = "http://app.test",
            ["Smtp:Host"] = mailpit.Hostname,
            ["Smtp:Port"] = SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Smtp:Security"] = "None",
            ["Smtp:From"] = "StartTI <nao-responda@startti.local>",
            // O TTL faz parte da declaração das filas de retry: todos os testes usam as mesmas esperas, curtas.
            ["RabbitMq:RetryDelays:0"] = "00:00:00.100",
            ["RabbitMq:RetryDelays:1"] = "00:00:00.200",
            ["RabbitMq:RetryDelays:2"] = "00:00:00.300",
        };
        foreach (var (key, value) in overrides)
            settings[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPersistence(configuration).AddRabbitMq(configuration).AddOutboxRelay(configuration);
        configure?.Invoke(services, configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public async Task ResetAsync()
    {
        await Execute("TRUNCATE outbox_messages, inbox_messages, password_reset_tokens, users CASCADE");
        await PurgeQueuesAsync();
    }

    public async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T> Scalar<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private async Task PurgeQueuesAsync()
    {
        await using var broker = await Broker.ConnectAsync(this);
        foreach (var queue in Topology.Queues)
            await broker.PurgeAsync(queue.Name);
    }
}

[CollectionDefinition(Name)]
public sealed class WorkerTestGroup : ICollectionFixture<WorkerFixture>
{
    public const string Name = "mensageria";
}
