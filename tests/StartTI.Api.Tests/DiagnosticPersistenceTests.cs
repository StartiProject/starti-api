using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StartTI.Application.Abstractions;
using StartTI.Application.Diagnostics;
using StartTI.Application.Events;
using StartTI.Domain.Diagnostics;
using StartTI.Persistence;

namespace StartTI.Api.Tests;

/// <summary>Mapeamento do diagnóstico contra o Postgres real: jsonb, xmin e índice parcial (ADR 0011).</summary>
public sealed class DiagnosticPersistenceTests(PostgresFixture database) : IntegrationTest(database)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private async Task<Guid> RegisteredUser()
    {
        using var client = Factory.CreateBrowserClient();
        var auth = await ReadAuth(await client.PostAsJsonAsync("/api/auth/register", RegisterBody()));
        return auth.User.Id;
    }

    private Questionnaire Questionnaire => Factory.Services.GetRequiredService<IQuestionnaireCatalog>().Current;

    private async Task<T> InScope<T>(Func<AppDbContext, IUnitOfWork, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }

    [Fact]
    public async Task Stores_answers_and_profile_as_jsonb_and_reads_them_back()
    {
        var userId = await RegisteredUser();
        var q = Questionnaire;
        var answers = q.Questions.ToDictionary(x => x.Id, x => x.Type == QuestionType.Scale
            ? DiagnosticAnswer.OnScale(4)
            : DiagnosticAnswer.Choice(x.Options[0].Id));

        var id = await InScope(async (db, uow) =>
        {
            var attempt = DiagnosticAttempt.Start(userId, q, Now);
            attempt.SaveAnswers(q, answers);
            attempt.Complete(q, Now);
            db.DiagnosticAttempts.Add(attempt);
            await uow.SaveChangesAsync(default);
            return attempt.Id;
        });

        var loaded = await InScope((db, _) => db.DiagnosticAttempts.SingleAsync(a => a.Id == id));

        Assert.Equal(DiagnosticStatus.Completed, loaded.Status);
        Assert.Equal(15, loaded.Answers.Count);
        Assert.Equal(4, loaded.Answers["quebra-cabeca"].Scale);
        Assert.Equal(5, loaded.Profile!.Scores.Count);
        Assert.Contains(loaded.Profile.Context, c => c.Label == "Horas por semana");
        Assert.NotEqual(0u, loaded.Version);
        Assert.Equal("completed", await Scalar<string>($"select status from diagnostic_attempts where id = '{id}'"));
    }

    [Fact]
    public async Task A_stale_copy_cannot_overwrite_a_newer_save()
    {
        var userId = await RegisteredUser();
        var q = Questionnaire;
        var id = await InScope(async (db, uow) =>
        {
            var attempt = DiagnosticAttempt.Start(userId, q, Now);
            db.DiagnosticAttempts.Add(attempt);
            await uow.SaveChangesAsync(default);
            return attempt.Id;
        });

        await using var tabA = Factory.Services.CreateAsyncScope();
        await using var tabB = Factory.Services.CreateAsyncScope();
        var dbA = tabA.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbB = tabB.ServiceProvider.GetRequiredService<AppDbContext>();
        var copyA = await dbA.DiagnosticAttempts.SingleAsync(a => a.Id == id);
        var copyB = await dbB.DiagnosticAttempts.SingleAsync(a => a.Id == id);

        copyA.SaveAnswers(q, new Dictionary<string, DiagnosticAnswer> { ["situacao"] = DiagnosticAnswer.Choice("estudando") });
        await tabA.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);

        copyB.SaveAnswers(q, new Dictionary<string, DiagnosticAnswer> { ["situacao"] = DiagnosticAnswer.Choice("outro") });
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => tabB.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default));

        var stored = await InScope((db, _) => db.DiagnosticAttempts.SingleAsync(a => a.Id == id));
        Assert.Equal("estudando", stored.Answers["situacao"].OptionId);
    }

    [Fact]
    public async Task The_outbox_event_is_not_saved_when_the_completion_is_not()
    {
        var userId = await RegisteredUser();
        var q = Questionnaire;
        var answers = q.Questions.ToDictionary(x => x.Id, x => x.Type == QuestionType.Scale
            ? DiagnosticAnswer.OnScale(3)
            : DiagnosticAnswer.Choice(x.Options[0].Id));
        var id = await InScope(async (db, uow) =>
        {
            var attempt = DiagnosticAttempt.Start(userId, q, Now);
            attempt.SaveAnswers(q, answers);
            db.DiagnosticAttempts.Add(attempt);
            await uow.SaveChangesAsync(default);
            return attempt.Id;
        });

        await using var tabA = Factory.Services.CreateAsyncScope();
        await using var tabB = Factory.Services.CreateAsyncScope();
        var copyA = await tabA.ServiceProvider.GetRequiredService<AppDbContext>().DiagnosticAttempts.SingleAsync(a => a.Id == id);
        var copyB = await tabB.ServiceProvider.GetRequiredService<AppDbContext>().DiagnosticAttempts.SingleAsync(a => a.Id == id);

        copyA.SaveAnswers(q, new Dictionary<string, DiagnosticAnswer> { ["situacao"] = DiagnosticAnswer.Choice("estudando") });
        await tabA.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);

        copyB.Complete(q, Now);
        tabB.ServiceProvider.GetRequiredService<IOutbox>().Add(new DiagnosticoConcluido(id, userId, copyB.QuestionnaireVersion));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => tabB.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default));

        Assert.Equal(0L, await Scalar<long>("select count(*) from outbox_messages"));
        Assert.Equal("in_progress", await Scalar<string>($"select status from diagnostic_attempts where id = '{id}'"));
    }

    [Fact]
    public async Task Allows_only_one_diagnostic_in_progress_per_person()
    {
        var userId = await RegisteredUser();
        var q = Questionnaire;

        await InScope(async (db, uow) =>
        {
            db.DiagnosticAttempts.Add(DiagnosticAttempt.Start(userId, q, Now));
            await uow.SaveChangesAsync(default);
            return 0;
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => InScope(async (db, uow) =>
        {
            db.DiagnosticAttempts.Add(DiagnosticAttempt.Start(userId, q, Now));
            await uow.SaveChangesAsync(default);
            return 0;
        }));
    }
}
