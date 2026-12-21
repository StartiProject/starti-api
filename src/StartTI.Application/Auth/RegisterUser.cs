using FluentValidation;
using Microsoft.Extensions.Options;
using StartTI.Application.Abstractions;
using StartTI.Application.Messaging;
using StartTI.Application.Users;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Users;

namespace StartTI.Application.Auth;

public sealed record RegisterUser(string Name, string Email, string Password, bool IsAdult, string AcceptedTermsVersion)
    : IRequest<Result<AuthResult>>
{
    public override string ToString() => nameof(RegisterUser);
}

internal sealed class RegisterUserValidator : AbstractValidator<RegisterUser>
{
    public RegisterUserValidator(IOptions<TermsOptions> terms)
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Informe o seu nome.")
            .MaximumLength(User.NameMaxLength).WithMessage($"Use até {User.NameMaxLength} caracteres.");

        RuleFor(x => x.Email).Must(e => Domain.Users.Email.Create(e).IsSuccess).WithMessage("Informe um e-mail válido.");

        RuleFor(x => x.Password).SetValidator(new PasswordRules());

        RuleFor(x => x.IsAdult).Equal(true).WithMessage("O StartTI é, por enquanto, só para maiores de 18 anos.");

        RuleFor(x => x.AcceptedTermsVersion).Equal(terms.Value.CurrentVersion)
            .WithMessage("Aceite a versão atual dos termos de uso e da política de privacidade.");
    }
}

internal sealed class PasswordRules : AbstractValidator<string>
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public PasswordRules()
    {
        RuleFor(p => p).NotEmpty().WithMessage("Crie uma senha.")
            .MinimumLength(MinLength).WithMessage($"A senha precisa ter pelo menos {MinLength} caracteres.")
            .MaximumLength(MaxLength).WithMessage($"A senha pode ter até {MaxLength} caracteres.")
            .Must(p => p.Any(char.IsLetter) && p.Any(char.IsDigit)).WithMessage("Use letras e números na senha.");
    }
}

internal sealed class RegisterUserHandler(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    SessionIssuer sessions,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    IOptions<CuratorshipOptions> curatorship,
    TimeProvider timeProvider) : IRequestHandler<RegisterUser, Result<AuthResult>>
{
    public async Task<Result<AuthResult>> Handle(RegisterUser request, CancellationToken cancellationToken)
    {
        var email = Email.Create(request.Email);
        if (!email.IsSuccess)
            return email.Error;

        if (await users.ExistsAsync(email.Value, cancellationToken).ConfigureAwait(false))
            return AuthErrors.RegistrationRejected;

        var user = User.Register(
            request.Name, email.Value, passwordHasher.Hash(request.Password), request.AcceptedTermsVersion, timeProvider.GetUtcNow());
        if (!user.IsSuccess)
            return user.Error;

        users.Add(user.Value);
        auditLog.Record(AuditEventType.UserRegistered, user.Value.Id);
        auditLog.Record(AuditEventType.TermsAccepted, user.Value.Id,
            new Dictionary<string, string> { ["termsVersion"] = request.AcceptedTermsVersion });

        // Concedido antes de emitir a sessão, para o token já sair com o perfil (ADR 0016).
        if (curatorship.Value.Includes(email.Value) && user.Value.GrantCurator())
        {
            auditLog.Record(AuditEventType.RoleGranted, user.Value.Id,
                new Dictionary<string, string> { ["role"] = UserRoleExtensions.CuratorValue, ["source"] = "configuration" });
        }

        var session = sessions.StartSession(user.Value);

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return session;
    }
}
