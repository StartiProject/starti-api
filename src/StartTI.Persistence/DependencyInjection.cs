using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StartTI.Application.Abstractions;
using StartTI.Application.Events;
using StartTI.Persistence.Outbox;
using StartTI.Persistence.Repositories;

namespace StartTI.Persistence;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Default";

    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' não configurada. Use variáveis de ambiente ou user-secrets.");

        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(options => options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention());

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IDiagnosticRepository, DiagnosticRepository>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IRecommendationRepository, RecommendationRepository>();
        services.AddScoped<IPasswordResetRepository, PasswordResetRepository>();
        services.AddScoped<IOutbox, OutboxWriter>();
        services.AddScoped<IInbox, InboxStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        return services;
    }
}
