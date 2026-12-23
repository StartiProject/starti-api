namespace StartTI.Domain.Auditing;

public enum AuditEventType
{
    UserRegistered,
    TermsAccepted,
    LoginSucceeded,
    LoginFailed,
    Logout,
    RefreshReuseDetected,
    DiagnosticStarted,
    DiagnosticCompleted,
    RoleGranted,
    TrailChosen,
    PasswordResetRequested,
    PasswordReset,
}

/// <summary>
/// Registro permanente de algo que aconteceu com uma conta. Os detalhes nunca contêm senha, token ou e-mail completo.
/// </summary>
public sealed class AuditEvent
{
    public const int TypeMaxLength = 50;

    private AuditEvent() { }

    public AuditEvent(AuditEventType type, Guid? userId, DateTimeOffset occurredAt, IReadOnlyDictionary<string, string>? details = null)
    {
        Type = type;
        UserId = userId;
        OccurredAt = occurredAt;
        Details = details is null ? new Dictionary<string, string>() : new Dictionary<string, string>(details);
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public AuditEventType Type { get; private set; }

    public Guid? UserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Dictionary<string, string> Details { get; private set; } = [];
}
