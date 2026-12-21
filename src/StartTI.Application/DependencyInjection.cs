using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StartTI.Application.Auth;
using StartTI.Application.Behaviors;
using StartTI.Application.Messaging;
using StartTI.Application.Users;

namespace StartTI.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TermsOptions>()
            .Bind(configuration.GetSection(TermsOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.CurrentVersion), "Terms:CurrentVersion é obrigatório.")
            .ValidateOnStart();
        services.AddOptions<CuratorshipOptions>().Bind(configuration.GetSection(CuratorshipOptions.SectionName));

        services.AddScoped<ISender, Sender>();
        services.AddScoped<SessionIssuer>();
        RegisterHandlers(services);

        // Ordem importa: o log envolve a validação, então falhas de validação também aparecem no log.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        return services;
    }

    private static void RegisterHandlers(IServiceCollection services)
    {
        var handlerInterface = typeof(IRequestHandler<,>);
        var registrations = typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false })
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == handlerInterface)
                .Select(i => (Service: i, Implementation: t)));

        foreach (var (service, implementation) in registrations)
            services.AddScoped(service, implementation);
    }
}
