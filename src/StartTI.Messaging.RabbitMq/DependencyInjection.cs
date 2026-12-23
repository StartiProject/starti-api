using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace StartTI.Messaging.RabbitMq;

public static class DependencyInjection
{
    public static IServiceCollection AddRabbitMq(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Username) && !string.IsNullOrWhiteSpace(o.Password),
                "RabbitMq:Username e RabbitMq:Password precisam vir do ambiente.")
            .ValidateOnStart();
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<IMessagePublisher, RabbitMqPublisher>();
        return services;
    }

    /// <summary>Registra um consumidor da fila <paramref name="queue"/>, resolvido num escopo novo por mensagem.</summary>
    public static IServiceCollection AddMessageHandler<THandler>(this IServiceCollection services, QueueDefinition queue)
        where THandler : class, IMessageHandler
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new HandlerRegistration(queue, typeof(THandler)));
        services.AddHostedService<RabbitMqConsumerHost>(); // idempotente: um só host para todos os handlers
        return services;
    }
}
