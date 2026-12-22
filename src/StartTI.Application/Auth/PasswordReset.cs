using System.Net;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StartTI.Application.Abstractions;
using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Users;

namespace StartTI.Application.Auth;

public static class PasswordResetErrors
{
    /// <summary>A mesma mensagem para link usado, vencido, substituído ou inventado.</summary>
    public static readonly Error InvalidLink = new("auth.reset_link_invalid",
        "Este link não vale mais. Peça um novo para trocar a senha.", ErrorType.Validation)
    {
        Fields = new Dictionary<string, string[]> { ["token"] = ["Este link não vale mais. Peça um novo para trocar a senha."] },
    };
}

public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Endereço público do app, base dos links nos e-mails (ex.: <c>http://localhost:8080</c>).</summary>
    public string PublicUrl { get; set; } = "";
}

/// <summary>
/// Pede o e-mail de recuperação (US-30). A resposta é a mesma exista a conta ou não. Se existe, grava o evento na outbox
/// e o Worker envia o e-mail. Além do limite por IP da API, cada conta tem um limite de pedidos por janela.
/// </summary>
public sealed record RequestPasswordReset(string Email) : IRequest<Result>
{
    public const int MaxRequestsPerWindow = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public override string ToString() => nameof(RequestPasswordReset);
}

internal sealed class RequestPasswordResetValidator : AbstractValidator<RequestPasswordReset>
{
    public RequestPasswordResetValidator() =>
        RuleFor(x => x.Email).Must(e => Domain.Users.Email.Create(e).IsSuccess).WithMessage("Informe um e-mail válido.");
}

internal sealed class RequestPasswordResetHandler(
    IUserRepository users,
    IPasswordResetRepository resets,
    IOutbox outbox,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : IRequestHandler<RequestPasswordReset, Result>
{
    public async Task<Result> Handle(RequestPasswordReset request, CancellationToken cancellationToken)
    {
        var user = await users.GetByEmailAsync(Email.Create(request.Email).Value!, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return Result.Success();

        var now = timeProvider.GetUtcNow();
        var recent = await resets.CountRequestsSinceAsync(user.Id, now - RequestPasswordReset.Window, cancellationToken).ConfigureAwait(false);
        if (recent >= RequestPasswordReset.MaxRequestsPerWindow)
            return Result.Success(); // calado de propósito: a resposta não pode mudar

        var requestId = Guid.CreateVersion7();
        outbox.Add(new RecuperacaoDeSenhaSolicitada(requestId, user.Id));
        auditLog.Record(AuditEventType.PasswordResetRequested, user.Id, new Dictionary<string, string> { ["requestId"] = requestId.ToString() });
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>Troca a senha com o token do link (US-30): usa o token e encerra todas as sessões da conta.</summary>
public sealed record ResetPassword(string Token, string NewPassword) : IRequest<Result>
{
    public override string ToString() => nameof(ResetPassword);
}

internal sealed class ResetPasswordValidator : AbstractValidator<ResetPassword>
{
    public ResetPasswordValidator()
    {
        RuleFor(x => x.Token).NotEmpty().WithMessage(PasswordResetErrors.InvalidLink.Message).MaximumLength(100);
        RuleFor(x => x.NewPassword).SetValidator(new PasswordRules());
    }
}

internal sealed class ResetPasswordHandler(
    IPasswordResetRepository resets,
    IUserRepository users,
    IRefreshTokenRepository refreshTokens,
    IPasswordResetTokens tokens,
    IPasswordHasher passwordHasher,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : IRequestHandler<ResetPassword, Result>
{
    public async Task<Result> Handle(ResetPassword request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = await resets.GetByHashAsync(tokens.Hash(request.Token), cancellationToken).ConfigureAwait(false);
        if (token is null || !token.IsUsable(now) || !await resets.IsNewestAsync(token, cancellationToken).ConfigureAwait(false))
            return PasswordResetErrors.InvalidLink;

        var user = await users.GetByIdAsync(token.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return PasswordResetErrors.InvalidLink;

        user.ChangePassword(passwordHasher.Hash(request.NewPassword));
        token.MarkUsed(now);
        await refreshTokens.RevokeAllAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        auditLog.Record(AuditEventType.PasswordReset, user.Id);

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>
/// Envia o e-mail de um pedido de recuperação (US-30). Roda no Worker. A ordem é a do desenho: grava (ou troca) o token
/// do pedido, envia o e-mail e só então quem chama grava a inbox. Se o SMTP falha, o retry gera um token novo para o
/// mesmo pedido; o anterior nunca chegou a ninguém.
/// </summary>
public sealed record SendPasswordResetEmail(Guid RequestId, Guid UserId) : IRequest<Result>;

internal sealed class SendPasswordResetEmailHandler(
    IUserRepository users,
    IPasswordResetRepository resets,
    IPasswordResetTokens tokens,
    IEmailSender email,
    IUnitOfWork unitOfWork,
    IOptions<AppOptions> app,
    TimeProvider timeProvider) : IRequestHandler<SendPasswordResetEmail, Result>
{
    public async Task<Result> Handle(SendPasswordResetEmail request, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return Result.Success(); // conta apagada depois do pedido: não há para quem enviar

        var now = timeProvider.GetUtcNow();
        var secret = tokens.Generate();
        var token = await resets.GetByRequestAsync(request.RequestId, cancellationToken).ConfigureAwait(false);
        if (token is { UsedAt: not null })
            return Result.Success(); // já foi usado: este e-mail saiu antes
        if (token is null)
            resets.Add(PasswordResetToken.Issue(user.Id, request.RequestId, secret.Hash, now));
        else
            token.Replace(secret.Hash, now);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var link = $"{app.Value.PublicUrl.TrimEnd('/')}/redefinir-senha?token={Uri.EscapeDataString(secret.Value)}";
        await email.SendAsync(PasswordResetEmail.Compose(user.Email.Value, user.FirstName, link), cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>Texto do e-mail, em português, sem dado além do primeiro nome.</summary>
public static class PasswordResetEmail
{
    public const string Subject = "Troque a sua senha do StartTI";

    public static EmailMessage Compose(string to, string firstName, string link)
    {
        var minutes = (int)PasswordResetToken.Lifetime.TotalMinutes;
        var text = $"""
            Olá, {firstName}!

            Recebemos um pedido para trocar a senha da sua conta no StartTI. Para criar uma senha nova, abra o link abaixo:

            {link}

            O link vale por {minutes} minutos e só pode ser usado uma vez. Ao trocar a senha, as sessões abertas são encerradas.

            Se não foi você, ignore este e-mail: a sua senha continua a mesma.
            """;
        var name = WebUtility.HtmlEncode(firstName);
        var href = WebUtility.HtmlEncode(link);
        var html = $"""
            <p>Olá, {name}!</p>
            <p>Recebemos um pedido para trocar a senha da sua conta no StartTI.</p>
            <p><a href="{href}">Criar uma senha nova</a></p>
            <p>O link vale por {minutes} minutos e só pode ser usado uma vez. Ao trocar a senha, as sessões abertas são encerradas.</p>
            <p>Se não foi você, ignore este e-mail: a sua senha continua a mesma.</p>
            """;
        return new EmailMessage(to, Subject, text, html);
    }
}

public static class PasswordResetRegistration
{
    /// <summary>Só o caso de uso que o Worker roda, sem o resto da Application.</summary>
    public static IServiceCollection AddPasswordResetWorker(this IServiceCollection services)
    {
        services.AddScoped<IRequestHandler<SendPasswordResetEmail, Result>, SendPasswordResetEmailHandler>();
        return services;
    }
}
