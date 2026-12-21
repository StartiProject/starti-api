namespace StartTI.Application.Users;

/// <summary>E-mails que recebem o perfil de curadoria (ADR 0016). Vem de configuração, nunca do repositório.</summary>
public sealed class CuratorshipOptions
{
    public const string SectionName = "Curatorship";

    public IReadOnlyList<string> Emails { get; set; } = [];

    internal bool Includes(Domain.Users.Email email) =>
        Emails.Any(e => string.Equals(e.Trim(), email.Value, StringComparison.OrdinalIgnoreCase));
}
