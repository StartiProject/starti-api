namespace StartTI.Worker.Outbox;

public sealed class OutboxRelayOptions
{
    public const string SectionName = "OutboxRelay";

    /// <summary>De quanto em quanto tempo o relay procura eventos pendentes (R-06.2: saem em até 5 s).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public int BatchSize { get; set; } = 50;

    /// <summary>Teto da espera entre tentativas quando o broker não confirma (R-06.3).</summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(30);
}
