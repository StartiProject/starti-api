using Microsoft.EntityFrameworkCore;
using StartTI.Application.Abstractions;
using StartTI.Domain.Auditing;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;
using StartTI.Domain.Users;

namespace StartTI.Persistence.Repositories;

internal sealed class UserRepository(AppDbContext db) : IUserRepository
{
    public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.Users.Include(u => u.Consents).FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken) =>
        db.Users.Include(u => u.Consents).FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

    public Task<bool> ExistsAsync(Email email, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.Email == email, cancellationToken);

    public void Add(User user) => db.Users.Add(user);
}

internal sealed class RefreshTokenRepository(AppDbContext db) : IRefreshTokenRepository
{
    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var token in active)
            token.Revoke(now);
    }

    public async Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var token in active)
            token.Revoke(now);
    }

    public void Add(RefreshToken token) => db.RefreshTokens.Add(token);
}

internal sealed class AuditLog(AppDbContext db, TimeProvider timeProvider) : IAuditLog
{
    public void Record(AuditEventType type, Guid? userId, IReadOnlyDictionary<string, string>? details = null) =>
        db.AuditEvents.Add(new AuditEvent(type, userId, timeProvider.GetUtcNow(), details));
}

internal sealed class DiagnosticRepository(AppDbContext db) : IDiagnosticRepository
{
    public Task<DiagnosticAttempt?> GetAsync(Guid id, Guid userId, CancellationToken cancellationToken) =>
        db.DiagnosticAttempts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, cancellationToken);

    public Task<DiagnosticAttempt?> GetInProgressAsync(Guid userId, CancellationToken cancellationToken) =>
        db.DiagnosticAttempts.FirstOrDefaultAsync(a => a.UserId == userId && a.Status == DiagnosticStatus.InProgress, cancellationToken);

    public Task<DiagnosticAttempt?> GetLatestCompletedAsync(Guid userId, CancellationToken cancellationToken) =>
        db.DiagnosticAttempts
            .Where(a => a.UserId == userId && a.Status == DiagnosticStatus.Completed)
            .OrderByDescending(a => a.CompletedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(DiagnosticAttempt attempt) => db.DiagnosticAttempts.Add(attempt);
}

internal sealed class UnitOfWork(AppDbContext db) : IUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new ConcurrencyConflictException("O registro foi alterado por outra gravação.", e);
        }
    }
}

internal sealed class RecommendationRepository(AppDbContext db) : IRecommendationRepository
{
    public Task<Recommendation?> GetByDiagnosticAsync(Guid diagnosticId, CancellationToken cancellationToken) =>
        db.Recommendations.FirstOrDefaultAsync(r => r.DiagnosticId == diagnosticId, cancellationToken);

    public Task<Recommendation?> GetLatestAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Recommendations.Where(r => r.UserId == userId).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    public Task<TrailChoice?> GetChoiceAsync(Guid userId, CancellationToken cancellationToken) =>
        db.TrailChoices.FirstOrDefaultAsync(c => c.UserId == userId, cancellationToken);

    public void Add(Recommendation recommendation) => db.Recommendations.Add(recommendation);

    public void Add(TrailChoice choice) => db.TrailChoices.Add(choice);
}

internal sealed class PasswordResetRepository(AppDbContext db) : IPasswordResetRepository
{
    public Task<PasswordResetToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.PasswordResetTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public Task<PasswordResetToken?> GetByRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        db.PasswordResetTokens.FirstOrDefaultAsync(t => t.RequestId == requestId, cancellationToken);

    // Uma nova tentativa do mesmo pedido troca o hash mas mantém created_at: um token de pedido mais novo continua mais novo.
    public async Task<bool> IsNewestAsync(PasswordResetToken token, CancellationToken cancellationToken) =>
        !await db.PasswordResetTokens.AnyAsync(t => t.UserId == token.UserId && t.Id != token.Id && t.CreatedAt > token.CreatedAt,
            cancellationToken).ConfigureAwait(false);

    public Task<int> CountRequestsSinceAsync(Guid userId, DateTimeOffset since, CancellationToken cancellationToken) =>
        db.AuditEvents.CountAsync(e => e.UserId == userId && e.Type == AuditEventType.PasswordResetRequested && e.OccurredAt >= since,
            cancellationToken);

    public void Add(PasswordResetToken token) => db.PasswordResetTokens.Add(token);
}
