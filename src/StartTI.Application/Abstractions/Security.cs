using StartTI.Domain.Users;

namespace StartTI.Application.Abstractions;

public enum PasswordCheck
{
    Failed,
    Succeeded,

    /// <summary>Senha correta, mas o hash usa parâmetros antigos e deve ser refeito.</summary>
    SucceededRehashNeeded,
}

public interface IPasswordHasher
{
    string Hash(string password);

    PasswordCheck Verify(string passwordHash, string password);
}

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt);

public interface IAccessTokenService
{
    AccessToken Create(User user);
}

public sealed record GeneratedRefreshToken(string Value, string Hash);

public interface IRefreshTokenGenerator
{
    TimeSpan Lifetime { get; }

    GeneratedRefreshToken Generate();

    string Hash(string token);
}

/// <summary>Um segredo aleatório e o seu hash (SHA-256). Só o hash vai para o banco.</summary>
public sealed record GeneratedSecret(string Value, string Hash);

/// <summary>Tokens dos links de recuperação de senha (US-30): 32 bytes aleatórios, em base64url.</summary>
public interface IPasswordResetTokens
{
    GeneratedSecret Generate();

    string Hash(string token);
}

/// <summary>Um e-mail pronto: texto simples e HTML.</summary>
public sealed record EmailMessage(string To, string Subject, string Text, string Html)
{
    public override string ToString() => $"{nameof(EmailMessage)}({Subject})";
}

/// <summary>Envio de e-mail. Lança exceção se o servidor recusar: quem chama decide se tenta de novo.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
