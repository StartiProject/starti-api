using Microsoft.EntityFrameworkCore;
using StartTI.Application.Events;

namespace StartTI.Persistence.Outbox;

internal sealed class InboxStore(AppDbContext db, TimeProvider timeProvider) : IInbox
{
    public Task<bool> HasProcessedAsync(Guid messageId, string consumer, CancellationToken cancellationToken) =>
        db.InboxMessages.AnyAsync(m => m.MessageId == messageId && m.Consumer == consumer, cancellationToken);

    public void Record(Guid messageId, string consumer) =>
        db.InboxMessages.Add(new InboxMessage(messageId, consumer, timeProvider.GetUtcNow()));
}
