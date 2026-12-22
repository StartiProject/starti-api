using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StartTI.Application.Abstractions;
using StartTI.Application.Diagnostics;
using StartTI.Application.Recommendations;
using StartTI.Infrastructure.Auth;
using StartTI.Infrastructure.Content;
using StartTI.Infrastructure.Email;

namespace StartTI.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(o => Encoding.UTF8.GetByteCount(o.SigningKey) >= JwtOptions.MinSigningKeyBytes,
                $"Jwt:SigningKey precisa ter pelo menos {JwtOptions.MinSigningKeyBytes} bytes. Configure por variável de ambiente ou user-secrets.")
            .Validate(o => o.AccessTokenMinutes > 0 && o.RefreshTokenDays > 0, "Durações do JWT precisam ser positivas.")
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAccessTokenService, JwtAccessTokenService>();
        services.AddSingleton<IPasswordHasher, PasswordHasherAdapter>();
        services.AddSingleton<IRefreshTokenGenerator, RefreshTokenGenerator>();
        services.TryAddSingleton<IPasswordResetTokens, PasswordResetTokens>();

        return services.AddContent(configuration);
    }

    /// <summary>E-mail por SMTP e os tokens do link de recuperação. Usado pelo Worker.</summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection(SmtpOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Host) && o.Port > 0, "Smtp:Host e Smtp:Port são obrigatórios.")
            .Validate(o => MimeKit.MailboxAddress.TryParse(o.From, out _), "Smtp:From precisa ser um endereço de e-mail.")
            .ValidateOnStart();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.TryAddSingleton<IPasswordResetTokens, PasswordResetTokens>();
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>Conteúdo curado (questionários e trilhas), validado ao subir. Usado pela API e pelo Worker.</summary>
    public static IServiceCollection AddContent(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<DiagnosticOptions>()
            .Bind(configuration.GetSection(DiagnosticOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.CurrentVersion), "Diagnostic:CurrentVersion é obrigatório.")
            .ValidateOnStart();
        services.AddSingleton<IQuestionnaireCatalog>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<DiagnosticOptions>>().Value;
            return YamlQuestionnaireCatalog.Load(ContentDirectory(options.ContentPath), options.CurrentVersion);
        });

        services.AddOptions<RecommendationOptions>()
            .Bind(configuration.GetSection(RecommendationOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.CurrentCatalogVersion), "Recommendation:CurrentCatalogVersion é obrigatório.")
            .ValidateOnStart();
        services.AddSingleton<ITrailCatalog>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<RecommendationOptions>>().Value;
            // As trilhas só podem usar dimensões que o questionário em uso pontua.
            var dimensions = sp.GetRequiredService<IQuestionnaireCatalog>().Current.Dimensions.Select(d => d.Id).ToList();
            return YamlTrailCatalog.Load(ContentDirectory(options.ContentPath), options.CurrentCatalogVersion, dimensions);
        });
        services.AddHostedService<ContentWarmup>();

        return services;
    }

    private static string ContentDirectory(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
