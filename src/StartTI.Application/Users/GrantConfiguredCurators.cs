using Microsoft.Extensions.Options;
using StartTI.Application.Abstractions;
using StartTI.Application.Messaging;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Users;

namespace StartTI.Application.Users;

/// <summary>
/// Promove para curadoria as contas já existentes com e-mail em <see cref="CuratorshipOptions"/>. Roda na inicialização
/// da API e é idempotente. Devolve quantas contas foram promovidas agora.
/// </summary>
public sealed record GrantConfiguredCurators : IRequest<Result<int>>;

internal sealed class GrantConfiguredCuratorsHandler(
    IUserRepository users,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    IOptions<CuratorshipOptions> curatorship) : IRequestHandler<GrantConfiguredCurators, Result<int>>
{
    public async Task<Result<int>> Handle(GrantConfiguredCurators request, CancellationToken cancellationToken)
    {
        var granted = 0;
        foreach (var configured in curatorship.Value.Emails)
        {
            var email = Email.Create(configured);
            if (!email.IsSuccess)
                continue;

            var user = await users.GetByEmailAsync(email.Value, cancellationToken).ConfigureAwait(false);
            if (user is null || !user.GrantCurator())
                continue;

            auditLog.Record(AuditEventType.RoleGranted, user.Id,
                new Dictionary<string, string> { ["role"] = UserRoleExtensions.CuratorValue, ["source"] = "configuration" });
            granted++;
        }

        if (granted > 0)
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return granted;
    }
}
