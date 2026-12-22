using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StartTI.Api.Controllers;
using StartTI.Application.Diagnostics;
using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Application.Recommendations;
using StartTI.Domain.Common;
using StartTI.Domain.Diagnostics;

namespace StartTI.Api.Tests;

/// <summary>US-23 e US-24 pela API. O Worker é simulado: o teste roda o mesmo caso de uso a partir da outbox.</summary>
public sealed class RecommendationFlowTests(PostgresFixture database) : IntegrationTest(database)
{
    protected override StartTIApiFactory CreateFactory() =>
        new(Database.ConnectionString, services: s => s.AddRecommendationWorker());

    private Questionnaire Questionnaire => Factory.Services.GetRequiredService<IQuestionnaireCatalog>().Current;

    private async Task<HttpClient> LoggedIn()
    {
        var client = Factory.CreateBrowserClient();
        var auth = await ReadAuth(await client.PostAsJsonAsync("/api/auth/register", RegisterBody()));
        UseBearer(client, auth.AccessToken);
        return client;
    }

    /// <summary>Responde tudo com a nota dada nas escalas e a opção dada nas escolhas, e conclui.</summary>
    private async Task<Guid> CompleteDiagnostic(HttpClient client, int scale, int option)
    {
        var diagnostic = (await (await client.PostAsync("/api/diagnostic/attempts", null)).Content.ReadFromJsonAsync<DiagnosticResponse>())!;
        foreach (var block in Questionnaire.Blocks)
        {
            var answers = block.Questions.ToDictionary(q => q.Id,
                q => q.Type == QuestionType.Scale ? new AnswerDto(null, scale) : new AnswerDto(q.Options[Math.Min(option, q.Options.Count - 1)].Id, null));
            var saved = await client.PutAsJsonAsync($"/api/diagnostic/attempts/{diagnostic.Id}/answers", new SaveAnswersRequest(diagnostic.Version, answers));
            diagnostic = (await saved.Content.ReadFromJsonAsync<DiagnosticResponse>())!;
        }
        var completed = await client.PostAsJsonAsync($"/api/diagnostic/attempts/{diagnostic.Id}/complete", new CompleteRequest(diagnostic.Version));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        return diagnostic.Id;
    }

    /// <summary>O que o Worker faria: cada evento da outbox ainda não enviado vira uma recomendação.</summary>
    private async Task RunWorker()
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "update outbox_messages set sent_at = now() where sent_at is null returning payload::text", connection);
        var payloads = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                payloads.Add(reader.GetString(0));

        foreach (var payload in payloads)
        {
            var concluded = JsonSerializer.Deserialize<DiagnosticoConcluido>(payload, JsonSerializerOptions.Web)!;
            await using var scope = Factory.Services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<IRequestHandler<RecommendTrails, Result>>();
            var result = await handler.Handle(new RecommendTrails(concluded.DiagnosticId, concluded.UserId), default);
            Assert.True(result.IsSuccess);
        }
    }

    private static async Task<RecommendationResponse> Recommendation(HttpClient client)
    {
        var response = await client.GetAsync("/api/recommendation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RecommendationResponse>())!;
    }

    private static Task<HttpResponseMessage> Choose(HttpClient client, string trailId) =>
        client.PutAsJsonAsync("/api/recommendation/choice", new ChooseTrailRequest(trailId));

    [Fact]
    public async Task Without_a_completed_diagnostic_there_is_no_recommendation()
    {
        using var client = await LoggedIn();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/recommendation")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Factory.CreateClient().GetAsync("/api/recommendation")).StatusCode);
    }

    [Fact]
    public async Task Is_pending_until_the_worker_calculates_and_then_ready_with_the_reasons()
    {
        using var client = await LoggedIn();
        var diagnosticId = await CompleteDiagnostic(client, scale: 5, option: 0);

        var pending = await Recommendation(client);
        Assert.Equal("pending", pending.Status);
        Assert.Null(pending.Previous);
        Assert.Null(pending.Trails);

        await RunWorker();
        var ready = await Recommendation(client);

        Assert.Equal("ready", ready.Status);
        Assert.Equal(diagnosticId, ready.DiagnosticId);
        Assert.InRange(ready.Trails!.Count, 1, 3);
        Assert.Equal(ready.Trails.Select(t => t.Affinity).OrderDescending(), ready.Trails.Select(t => t.Affinity));
        if (ready.Balanced == false)
            Assert.All(ready.Trails, t => Assert.True(t.Affinity >= 60));
        Assert.All(ready.Trails, t =>
        {
            Assert.Equal(2, t.Reasons.Count);
            Assert.False(string.IsNullOrEmpty(t.Name));
            Assert.False(string.IsNullOrEmpty(t.Description));
        });
        Assert.Null(ready.ChosenTrailId);
        Assert.Equal(1L, await Scalar<long>("select count(*) from recommendations where catalog_version = 'trilhas-v1'"));
    }

    [Fact]
    public async Task Calculating_the_same_diagnostic_twice_keeps_one_recommendation()
    {
        using var client = await LoggedIn();
        await CompleteDiagnostic(client, scale: 4, option: 0);
        await RunWorker();
        await Execute("update outbox_messages set sent_at = null"); // o mesmo evento entregue de novo
        await RunWorker();

        Assert.Equal(1L, await Scalar<long>("select count(*) from recommendations"));
    }

    [Fact]
    public async Task Redoing_shows_the_previous_recommendation_while_the_new_one_is_calculated()
    {
        using var client = await LoggedIn();
        var first = await CompleteDiagnostic(client, scale: 5, option: 0);
        await RunWorker();

        var second = await CompleteDiagnostic(client, scale: 1, option: 1);
        var pending = await Recommendation(client);
        Assert.Equal("pending", pending.Status);
        Assert.Equal(first, pending.Previous!.DiagnosticId);

        await RunWorker();
        var ready = await Recommendation(client);
        Assert.Equal("ready", ready.Status);
        Assert.Equal(second, ready.DiagnosticId);
        Assert.Null(ready.Previous);
    }

    [Fact]
    public async Task Choosing_and_switching_the_trail_is_audited()
    {
        using var client = await LoggedIn();
        await CompleteDiagnostic(client, scale: 5, option: 0);
        Assert.Equal(HttpStatusCode.NotFound, (await Choose(client, "dados")).StatusCode);
        await RunWorker();
        var trails = (await Recommendation(client)).Trails!;
        Assert.True(trails.Count >= 2, "O perfil do teste precisa de pelo menos duas trilhas.");

        Assert.Equal(HttpStatusCode.NoContent, (await Choose(client, trails[0].Id)).StatusCode);
        Assert.Equal(trails[0].Id, (await Recommendation(client)).ChosenTrailId);
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(client, trails[0].Id)).StatusCode); // mesma: sem auditoria nova
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(client, trails[1].Id)).StatusCode);

        var current = await Recommendation(client);
        Assert.Equal(trails[1].Id, current.ChosenTrailId);
        Assert.False(current.ChosenTrailOutdated);
        Assert.Equal(1L, await Scalar<long>("select count(*) from trail_choices"));
        Assert.Equal(2L, await Scalar<long>("select count(*) from audit_events where type = 'trail_chosen'"));
        Assert.Equal(trails[0].Id, await Scalar<string>(
            $"select details->>'previousTrailId' from audit_events where type = 'trail_chosen' and details->>'trailId' = '{trails[1].Id}'"));
    }

    [Fact]
    public async Task A_trail_outside_the_recommendation_is_rejected_on_its_field()
    {
        using var client = await LoggedIn();
        await CompleteDiagnostic(client, scale: 5, option: 0);
        await RunWorker();
        var recommended = (await Recommendation(client)).Trails!.Select(t => t.Id).ToHashSet();
        var outside = Factory.Services.GetRequiredService<ITrailCatalog>().Current.Trails.First(t => !recommended.Contains(t.Id)).Id;

        foreach (var trailId in (string[])[outside, "nao-existe", ""])
        {
            var response = await Choose(client, trailId);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("trailId", out _) ||
                        problem.RootElement.GetProperty("errors").TryGetProperty("TrailId", out _));
        }
        Assert.Equal(0L, await Scalar<long>("select count(*) from trail_choices"));
    }

    [Fact]
    public async Task The_choice_stays_after_redoing_and_says_when_it_is_outside_the_new_recommendation()
    {
        using var client = await LoggedIn();
        await CompleteDiagnostic(client, scale: 5, option: 0);
        await RunWorker();
        var first = (await Recommendation(client)).Trails!.Select(t => t.Id).ToList();

        await CompleteDiagnostic(client, scale: 1, option: 1);
        await RunWorker();
        var second = (await Recommendation(client)).Trails!.Select(t => t.Id).ToList();
        var dropped = first.FirstOrDefault(t => !second.Contains(t));
        Assert.True(dropped is not null, $"Os perfis do teste precisam mudar as trilhas: {string.Join(",", first)} / {string.Join(",", second)}.");

        // A escolha feita na recomendação anterior, antes de refazer. Vai direto no banco porque só depois de refazer
        // o teste sabe qual trilha a recomendação nova deixou de fora.
        await ChooseInOldRecommendation(dropped!);

        var after = await Recommendation(client);
        Assert.Equal(dropped, after.ChosenTrailId);
        Assert.True(after.ChosenTrailOutdated);
        Assert.False(string.IsNullOrWhiteSpace(after.ChosenTrailName));

        Assert.Equal(HttpStatusCode.NoContent, (await Choose(client, second[0])).StatusCode);
        Assert.False((await Recommendation(client)).ChosenTrailOutdated);
    }

    private async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task ChooseInOldRecommendation(string trailId)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            insert into trail_choices (user_id, trail_id, recommendation_id, chosen_at)
            select user_id, @trail, id, now() from recommendations order by created_at limit 1
            """, connection);
        command.Parameters.AddWithValue("trail", trailId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }
}
