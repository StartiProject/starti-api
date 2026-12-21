namespace StartTI.Domain.Users;

/// <summary>Perfil da conta (ADR 0016). Toda conta nasce <see cref="Member"/>; a curadoria usa o CMS.</summary>
public enum UserRole
{
    Member,
    Curator,
}

public static class UserRoleExtensions
{
    public const string MemberValue = "member";
    public const string CuratorValue = "curator";
    public const int MaxLength = 20;

    /// <summary>Valor usado no banco, no JWT (claim <c>role</c>) e na API.</summary>
    public static string ToValue(this UserRole role) => role == UserRole.Curator ? CuratorValue : MemberValue;

    public static UserRole Parse(string value) => value == CuratorValue ? UserRole.Curator : UserRole.Member;
}
