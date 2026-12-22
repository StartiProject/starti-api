using System.Text.Json;
using StartTI.Application.Events;

namespace StartTI.Persistence.Outbox;

/// <summary>Só adiciona a linha no contexto: ela é gravada no mesmo SaveChanges do caso de uso (R-06.1).</summary>
internal sealed class OutboxWriter(AppDbContext db, TimeProvider timeProvider) : IOutbox
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Add(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Json);
        db.OutboxMessages.Add(new OutboxMessage(integrationEvent.Type, payload, timeProvider.GetUtcNow()));
    }
}
