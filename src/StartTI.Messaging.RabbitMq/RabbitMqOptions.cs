namespace StartTI.Messaging.RabbitMq;

/// <summary>Conexão com o broker. Usuário e senha vêm do ambiente, nunca do appsettings (segredos fora do git).</summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>Exchange topic de todos os eventos de integração.</summary>
    public string Exchange { get; set; } = Topology.EventsExchange;

    /// <summary>
    /// Espera antes de cada nova tentativa de um consumidor (R-06.5). Vazio usa 5 s, 30 s e 2 min. Mudar com filas já
    /// criadas exige apagar as filas de retry no broker, porque o TTL faz parte da declaração.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; set; } = [];

    public IReadOnlyList<TimeSpan> EffectiveRetryDelays => RetryDelays.Count > 0 ? RetryDelays : DefaultRetryDelays;

    private static readonly TimeSpan[] DefaultRetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];
}
