using StartTI.Application.Auth;
using StartTI.Application.Recommendations;
using StartTI.Messaging.RabbitMq;
using StartTI.Worker.Consumers;
using StartTI.Worker.Outbox;

namespace StartTI.Worker;

public static class DependencyInjection
{
    public static IServiceCollection AddOutboxRelay(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OutboxRelayOptions>().Bind(configuration.GetSection(OutboxRelayOptions.SectionName));
        services.AddSingleton<OutboxRelay>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxRelay>());
        return services;
    }

    /// <summary>Os consumidores do Worker, cada um na sua fila.</summary>
    public static IServiceCollection AddConsumers(this IServiceCollection services) =>
        services
            .AddRecommendationWorker()
            .AddMessageHandler<RecommendationConsumer>(Topology.Recommendation)
            .AddPasswordResetWorker()
            .AddMessageHandler<PasswordResetConsumer>(Topology.PasswordReset);
}
