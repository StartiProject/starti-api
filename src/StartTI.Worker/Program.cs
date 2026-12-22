using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using StartTI.Worker;

// Worker do StartTI (ADR 0018): publica a outbox no RabbitMQ e roda os consumidores. A API não depende dele.
var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddPersistence(builder.Configuration)
    .AddRabbitMq(builder.Configuration)
    .AddOutboxRelay(builder.Configuration);

await builder.Build().RunAsync().ConfigureAwait(false);
