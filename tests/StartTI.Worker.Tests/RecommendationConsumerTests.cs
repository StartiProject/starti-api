using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StartTI.Application.Abstractions;
using StartTI.Application.Diagnostics;
using StartTI.Application.Events;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Users;
using StartTI.Infrastructure;
using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using StartTI.Worker.Outbox;

namespace StartTI.Worker.Tests;

/// <summary>US-23 de ponta a ponta no Worker: evento na outbox → RabbitMQ → consumidor → recomendação gravada.</summary>
[Collection(WorkerTestGroup.Name)]
public sealed class RecommendationConsumerTests(WorkerFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Uma pessoa com diagnóstico concluído e o evento na outbox, como o CompleteDiagnostic deixa.</summary>
    private static async Task<Guid> CompletedDiagnostic(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var questionnaire = scope.ServiceProvider.GetRequiredService<IQuestionnaireCatalog>().Current;
        var now = DateTimeOffset.UtcNow;

        var user = User.Register("Ana Silva", Email.FromTrusted($"{Guid.NewGuid():N}@example.com"), "hash", "2027-01", now).Value!;
        db.Users.Add(user);
        var attempt = DiagnosticAttempt.Start(user.Id, questionnaire, now);
        attempt.SaveAnswers(questionnaire, questionnaire.Questions.ToDictionary(q => q.Id,
            q => q.Type == QuestionType.Scale ? DiagnosticAnswer.OnScale(5) : DiagnosticAnswer.Choice(q.Options[0].Id)));
        attempt.Complete(questionnaire, now);
        db.DiagnosticAttempts.Add(attempt);
        scope.ServiceProvider.GetRequiredService<IOutbox>().Add(new DiagnosticoConcluido(attempt.Id, user.Id, attempt.QuestionnaireVersion));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);
        return attempt.Id;
    }

    [Fact]
    public async Task A_completed_diagnostic_becomes_a_recommendation_once()
    {
        await using var services = fixture.Services(new Dictionary<string, string?>(), (s, configuration) => s.AddContent(configuration).AddConsumers());
        var diagnosticId = await CompletedDiagnostic(services);
        var hosts = services.GetServices<IHostedService>().ToList();
        foreach (var host in hosts)
            await host.StartAsync(default);

        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await fixture.Scalar<long>($"select count(*) from recommendations where diagnostic_id = '{diagnosticId}'") == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "A recomendação não foi gravada em 10 segundos.");
                await Task.Delay(100);
            }

            // O mesmo evento de novo (o relay pode publicar duas vezes): a inbox impede uma segunda recomendação.
            await fixture.Execute("update outbox_messages set sent_at = null, next_attempt_at = now()");
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (await fixture.Scalar<long>("select count(*) from outbox_messages where sent_at is null") > 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "O evento repetido não saiu.");
                await Task.Delay(100);
            }
            await Task.Delay(500);
        }
        finally
        {
            foreach (var host in hosts)
                await host.StopAsync(default);
        }

        Assert.Equal(1L, await fixture.Scalar<long>("select count(*) from recommendations"));
        Assert.Equal(1L, await fixture.Scalar<long>($"select count(*) from inbox_messages where consumer = '{Topology.Recommendation.Name}'"));
        Assert.Equal("trilhas-v1", await fixture.Scalar<string>("select catalog_version from recommendations"));
        Assert.True(await fixture.Scalar<int>("select jsonb_array_length(items) from recommendations") is >= 1 and <= 3);
    }
}
