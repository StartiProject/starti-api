using Microsoft.EntityFrameworkCore;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;
using StartTI.Domain.Users;
using StartTI.Persistence.Outbox;

namespace StartTI.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, TimeProvider timeProvider) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Consent> Consents => Set<Consent>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<DiagnosticAttempt> DiagnosticAttempts => Set<DiagnosticAttempt>();

    public DbSet<Recommendation> Recommendations => Set<Recommendation>();

    public DbSet<TrailChoice> TrailChoices => Set<TrailChoice>();

    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // pgvector é habilitado desde o início: a recomendação por RAG (Sprint 3) guarda embeddings no próprio Postgres.
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAuditDates();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAuditDates();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAuditDates()
    {
        var now = timeProvider.GetUtcNow();

        foreach (var entry in ChangeTracker.Entries<Entity>())
        {
            if (entry.State == EntityState.Added)
                entry.Entity.MarkCreated(now);
            else if (entry.State == EntityState.Modified)
                entry.Entity.MarkUpdated(now);
        }
    }
}
