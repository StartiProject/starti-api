using StartTI.Application;
using StartTI.Infrastructure;
using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using StartTI.Worker;
using StartTI.Worker.Consumers;

// Worker do StartTI (ADR 0018): publica a outbox no RabbitMQ e roda os consumidores. A API não depende dele.
var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddContent(builder.Configuration)
    .AddEmail(builder.Configuration)
    .AddAppOptions(builder.Configuration)
    .AddPersistence(builder.Configuration)
    .AddRabbitMq(builder.Configuration)
    .AddOutboxRelay(builder.Configuration)
    .AddConsumers();

await builder.Build().RunAsync().ConfigureAwait(false);
