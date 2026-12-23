using StartTI.Domain.Common;

namespace StartTI.Domain.Users;

/// <summary>
/// Token de um pedido de recuperação de senha (US-30). Só o hash fica no banco; o token em claro existe só no e-mail.
/// Vale 30 minutos, uma vez, e só o mais novo da conta: um pedido mais recente invalida os anteriores.
/// </summary>
public sealed class PasswordResetToken : Entity
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private PasswordResetToken() { }

    private PasswordResetToken(Guid userId, Guid requestId, string tokenHash, DateTimeOffset now)
    {
        UserId = userId;
        RequestId = requestId;
        TokenHash = tokenHash;
        ExpiresAt = now + Lifetime;
    }

    public static PasswordResetToken Issue(Guid userId, Guid requestId, string tokenHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        return new PasswordResetToken(userId, requestId, tokenHash, now);
    }

    public Guid UserId { get; private set; }

    /// <summary>O pedido que gerou o token: uma nova tentativa do mesmo pedido troca o token em vez de criar outro.</summary>
    public Guid RequestId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    /// <summary>
    /// Nova tentativa de envio do mesmo pedido (o e-mail anterior falhou): token novo, prazo contado de novo. O antigo
    /// nunca chegou a ninguém.
    /// </summary>
    public void Replace(string tokenHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        if (UsedAt is not null)
            throw new InvalidOperationException("Token já usado não é substituído.");
        TokenHash = tokenHash;
        ExpiresAt = now + Lifetime;
    }

    public bool IsUsable(DateTimeOffset now) => UsedAt is null && now < ExpiresAt;

    public void MarkUsed(DateTimeOffset now) => UsedAt = now;
}
