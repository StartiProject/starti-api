using StartTI.Domain.Auditing;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;
using StartTI.Domain.Users;

namespace StartTI.Application.Abstractions;

public interface IUserRepository
{
    Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Email email, CancellationToken cancellationToken);

    void Add(User user);
}

public interface IRefreshTokenRepository
{
    Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>Revoga todas as sessões abertas da conta (troca de senha).</summary>
    Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Revoga todos os tokens ativos de uma família (sessão) de uma só vez.</summary>
    Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken);

    void Add(RefreshToken token);
}

/// <summary>Grava eventos de auditoria junto com a transação do caso de uso.</summary>
public interface IAuditLog
{
    void Record(AuditEventType type, Guid? userId, IReadOnlyDictionary<string, string>? details = null);
}

/// <summary>Diagnósticos sempre filtrados pelo dono: o de outra pessoa não existe para quem pergunta.</summary>
public interface IDiagnosticRepository
{
    Task<DiagnosticAttempt?> GetAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<DiagnosticAttempt?> GetInProgressAsync(Guid userId, CancellationToken cancellationToken);

    Task<DiagnosticAttempt?> GetLatestCompletedAsync(Guid userId, CancellationToken cancellationToken);

    void Add(DiagnosticAttempt attempt);
}

/// <summary>Recomendações e a trilha escolhida, sempre filtradas pela pessoa.</summary>
public interface IRecommendationRepository
{
    Task<Recommendation?> GetByDiagnosticAsync(Guid diagnosticId, CancellationToken cancellationToken);

    /// <summary>A recomendação mais recente da pessoa, de qualquer diagnóstico.</summary>
    Task<Recommendation?> GetLatestAsync(Guid userId, CancellationToken cancellationToken);

    Task<TrailChoice?> GetChoiceAsync(Guid userId, CancellationToken cancellationToken);

    void Add(Recommendation recommendation);

    void Add(TrailChoice choice);
}

/// <summary>Tokens e pedidos de recuperação de senha (US-30).</summary>
public interface IPasswordResetRepository
{
    Task<PasswordResetToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken);

    Task<PasswordResetToken?> GetByRequestAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>Se este é o token mais novo da conta: um pedido mais recente invalida os anteriores.</summary>
    Task<bool> IsNewestAsync(PasswordResetToken token, CancellationToken cancellationToken);

    /// <summary>Quantos pedidos a conta fez desde <paramref name="since"/> (limite por e-mail).</summary>
    Task<int> CountRequestsSinceAsync(Guid userId, DateTimeOffset since, CancellationToken cancellationToken);

    void Add(PasswordResetToken token);
}

public interface IUnitOfWork
{
    /// <summary>Grava tudo numa transação. Lança <see cref="ConcurrencyConflictException"/> se outra gravação veio antes.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>Outra requisição alterou o mesmo registro entre a leitura e a gravação (concorrência otimista).</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException() { }

    public ConcurrencyConflictException(string message) : base(message) { }

    public ConcurrencyConflictException(string message, Exception innerException) : base(message, innerException) { }
}
