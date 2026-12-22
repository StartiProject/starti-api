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
}
