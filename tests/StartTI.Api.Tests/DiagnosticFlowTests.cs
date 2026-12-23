using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StartTI.Api.Controllers;
using StartTI.Application.Diagnostics;
using StartTI.Domain.Diagnostics;

namespace StartTI.Api.Tests;

/// <summary>US-07 a US-11 e US-14 pela API, contra o Postgres real.</summary>
public sealed class DiagnosticFlowTests(PostgresFixture database) : IntegrationTest(database)
{
    private Questionnaire Questionnaire => Factory.Services.GetRequiredService<IQuestionnaireCatalog>().Current;

    private async Task<HttpClient> LoggedIn(string email = "ana@example.com")
    {
        var client = Factory.CreateBrowserClient();
        var auth = await ReadAuth(await client.PostAsJsonAsync("/api/auth/register", RegisterBody(email)));
        UseBearer(client, auth.AccessToken);
        return client;
    }

    private static async Task<DiagnosticResponse> Start(HttpClient client) =>
        (await (await client.PostAsync("/api/diagnostic/attempts", null)).Content.ReadFromJsonAsync<DiagnosticResponse>())!;

    /// <summary>Respostas de um bloco: escala com o valor dado, escolha com a opção de índice dado.</summary>
    private Dictionary<string, AnswerDto> Block(string blockId, int scale = 4, int option = 0) =>
        Questionnaire.Blocks.Single(b => b.Id == blockId).Questions.ToDictionary(
            q => q.Id,
            q => q.Type == QuestionType.Scale ? new AnswerDto(null, scale) : new AnswerDto(q.Options[option].Id, null));

    private static Task<HttpResponseMessage> Save(HttpClient client, Guid id, uint version, Dictionary<string, AnswerDto> answers) =>
        client.PutAsJsonAsync($"/api/diagnostic/attempts/{id}/answers", new SaveAnswersRequest(version, answers));

    private async Task<DiagnosticResponse> AnswerEverything(HttpClient client, DiagnosticResponse diagnostic, int scale = 4, int option = 0)
    {
        foreach (var block in Questionnaire.Blocks)
        {
            var response = await Save(client, diagnostic.Id, diagnostic.Version, Block(block.Id, scale, option));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            diagnostic = (await response.Content.ReadFromJsonAsync<DiagnosticResponse>())!;
        }
        return diagnostic;
    }

    private static async Task<string> Code(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task Questionnaire_requires_login_and_hides_the_weights()
    {
        using var anonymous = Factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/diagnostic/questionnaire")).StatusCode);

        using var client = await LoggedIn();
        var raw = await client.GetStringAsync("/api/diagnostic/questionnaire");
        var questionnaire = JsonSerializer.Deserialize<QuestionnaireResponse>(raw, JsonSerializerOptions.Web)!;

        Assert.Equal("diagnostico-v1", questionnaire.Version);
        Assert.Equal(15, questionnaire.QuestionCount);
        Assert.Equal(["momento", "afinidades", "situacoes"], questionnaire.Blocks.Select(b => b.Id));
        Assert.DoesNotContain("weights", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Starting_twice_resumes_the_same_diagnostic_and_audits_once()
    {
        using var client = await LoggedIn();

        var first = await client.PostAsync("/api/diagnostic/attempts", null);
        var second = await client.PostAsync("/api/diagnostic/attempts", null);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var a = await first.Content.ReadFromJsonAsync<DiagnosticResponse>();
        var b = await second.Content.ReadFromJsonAsync<DiagnosticResponse>();
        Assert.Equal(a!.Id, b!.Id);
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'diagnostic_started'"));
    }

    [Fact]
    public async Task Answers_are_saved_by_block_and_come_back_when_resuming()
    {
        using var client = await LoggedIn();
        var diagnostic = await Start(client);

        var saved = await Save(client, diagnostic.Id, diagnostic.Version, Block("momento", option: 2));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var afterSave = (await saved.Content.ReadFromJsonAsync<DiagnosticResponse>())!;
        Assert.NotEqual(diagnostic.Version, afterSave.Version);

        var current = (await client.GetFromJsonAsync<DiagnosticResponse>("/api/diagnostic/attempts/current"))!;
        Assert.Equal(4, current.Answers.Count);
        Assert.Equal("procurando", current.Answers["situacao"].OptionId);
        Assert.Equal(afterSave.Version, current.Version);
    }

    [Fact]
    public async Task A_save_from_a_stale_tab_gets_409_and_keeps_the_newer_answers()
    {
        using var client = await LoggedIn();
        var loadedByBothTabs = await Start(client);

        Assert.Equal(HttpStatusCode.OK, (await Save(client, loadedByBothTabs.Id, loadedByBothTabs.Version, Block("momento", option: 0))).StatusCode);
        var stale = await Save(client, loadedByBothTabs.Id, loadedByBothTabs.Version, Block("momento", option: 3));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("diagnostic.changed_elsewhere", await Code(stale));
        var current = (await client.GetFromJsonAsync<DiagnosticResponse>("/api/diagnostic/attempts/current"))!;
        Assert.Equal("estudando", current.Answers["situacao"].OptionId);
    }

    [Fact]
    public async Task An_invalid_answer_is_rejected_on_its_field()
    {
        using var client = await LoggedIn();
        var diagnostic = await Start(client);

        var response = await Save(client, diagnostic.Id, diagnostic.Version,
            new Dictionary<string, AnswerDto> { ["quebra-cabeca"] = new(null, 9) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("quebra-cabeca", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_persons_diagnostic_does_not_exist_for_you()
    {
        using var ana = await LoggedIn("ana@example.com");
        using var bia = await LoggedIn("bia@example.com");
        var anas = await Start(ana);

        var response = await Save(bia, anas.Id, anas.Version, Block("momento"));
        var complete = await bia.PostAsJsonAsync($"/api/diagnostic/attempts/{anas.Id}/complete", new CompleteRequest(anas.Version));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, complete.StatusCode);
    }

    [Fact]
    public async Task Completing_needs_every_answer()
    {
        using var client = await LoggedIn();
        var diagnostic = await Start(client);
        var saved = (await (await Save(client, diagnostic.Id, diagnostic.Version, Block("momento"))).Content.ReadFromJsonAsync<DiagnosticResponse>())!;

        var response = await client.PostAsJsonAsync($"/api/diagnostic/attempts/{diagnostic.Id}/complete", new CompleteRequest(saved.Version));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("diagnostic.incomplete", await Code(response));
    }

    [Fact]
    public async Task Completing_returns_the_profile_and_audits_it()
    {
        using var client = await LoggedIn();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/profile")).StatusCode);
        var diagnostic = await AnswerEverything(client, await Start(client), scale: 5, option: 0);

        var response = await client.PostAsJsonAsync($"/api/diagnostic/attempts/{diagnostic.Id}/complete", new CompleteRequest(diagnostic.Version));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = (await response.Content.ReadFromJsonAsync<ProfileResponse>())!;
        Assert.Equal(["logica", "visual", "pessoas", "dados", "qualidade"], profile.Scores.Select(s => s.Id));
        Assert.All(profile.Scores, s => Assert.InRange(s.Score, 0, 100));
        Assert.Equal(2, profile.Strongest.Count);
        Assert.Equal(4, profile.Context.Count);

        var stored = (await client.GetFromJsonAsync<ProfileResponse>("/api/profile"))!;
        Assert.Equal(profile.DiagnosticId, stored.DiagnosticId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/diagnostic/attempts/current")).StatusCode);
        Assert.Equal(1L, await Scalar<long>(
            "select count(*) from audit_events where type = 'diagnostic_completed' and details->>'questionnaireVersion' = 'diagnostico-v1'"));
    }

    [Fact]
    public async Task Completing_records_the_event_in_the_outbox_with_ids_only()
    {
        using var client = await LoggedIn();
        var diagnostic = await AnswerEverything(client, await Start(client));

        var incomplete = await client.PostAsJsonAsync($"/api/diagnostic/attempts/{Guid.NewGuid()}/complete", new CompleteRequest(diagnostic.Version));
        Assert.Equal(HttpStatusCode.NotFound, incomplete.StatusCode);
        Assert.Equal(0L, await Scalar<long>("select count(*) from outbox_messages"));

        var response = await client.PostAsJsonAsync($"/api/diagnostic/attempts/{diagnostic.Id}/complete", new CompleteRequest(diagnostic.Version));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(1L, await Scalar<long>(
            "select count(*) from outbox_messages where type = 'diagnostico.concluido.v1' and sent_at is null"));
        Assert.Equal(diagnostic.Id.ToString(), await Scalar<string>("select payload->>'diagnosticId' from outbox_messages"));
        Assert.Equal("diagnostico-v1", await Scalar<string>("select payload->>'questionnaireVersion' from outbox_messages"));
        // R-06.7: nada além de ids e versão na mensagem.
        var payload = await Scalar<string>("select payload::text from outbox_messages");
        Assert.DoesNotContain("ana@example.com", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Ana", payload, StringComparison.Ordinal);
        Assert.Equal(["diagnosticId", "questionnaireVersion", "type", "userId"],
            JsonDocument.Parse(payload).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Redoing_keeps_the_old_profile_until_the_new_one_is_completed()
    {
        using var client = await LoggedIn();
        var first = await AnswerEverything(client, await Start(client), scale: 5);
        await client.PostAsJsonAsync($"/api/diagnostic/attempts/{first.Id}/complete", new CompleteRequest(first.Version));

        var redo = await client.PostAsync("/api/diagnostic/attempts", null);
        Assert.Equal(HttpStatusCode.Created, redo.StatusCode);
        var second = (await redo.Content.ReadFromJsonAsync<DiagnosticResponse>())!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Id, (await client.GetFromJsonAsync<ProfileResponse>("/api/profile"))!.DiagnosticId);

        second = await AnswerEverything(client, second, scale: 1, option: 1);
        await client.PostAsJsonAsync($"/api/diagnostic/attempts/{second.Id}/complete", new CompleteRequest(second.Version));

        Assert.Equal(second.Id, (await client.GetFromJsonAsync<ProfileResponse>("/api/profile"))!.DiagnosticId);
        Assert.Equal(2L, await Scalar<long>("select count(*) from diagnostic_attempts where status = 'completed'"));
    }
}
