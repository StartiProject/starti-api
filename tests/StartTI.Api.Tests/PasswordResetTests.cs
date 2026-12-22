using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StartTI.Application.Abstractions;
using StartTI.Application.Auth;
using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Domain.Common;

namespace StartTI.Api.Tests;

/// <summary>US-30 pela API. O Worker é simulado: o teste roda o mesmo caso de uso a partir da outbox, com um e-mail falso.</summary>
public sealed class PasswordResetTests(PostgresFixture database) : IntegrationTest(database)
{
    private const string NewPassword = "senhanova2027";

    private readonly FakeEmailSender emails = new();

    protected override StartTIApiFactory CreateFactory() => new(
        Database.ConnectionString,
        settings: new Dictionary<string, string> { ["RateLimiting:PasswordReset:PermitLimit"] = "1000" },
        services: s => s.AddPasswordResetWorker()
            .Configure<AppOptions>(o => o.PublicUrl = "http://app.test")
            .AddSingleton<IEmailSender>(emails));

    private sealed class FakeEmailSender : IEmailSender
    {
        public ConcurrentQueue<EmailMessage> Sent { get; } = new();

        public bool Fail { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (Fail)
                throw new InvalidOperationException("SMTP fora do ar");
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private async Task<HttpClient> Registered(string email = "ana@example.com")
    {
        var client = Factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register", RegisterBody(email))).StatusCode);
        return client;
    }

    private async Task<HttpStatusCode> RequestReset(string email = "ana@example.com")
    {
        using var client = Factory.CreateClient();
        return (await client.PostAsJsonAsync("/api/auth/password-reset", new { email })).StatusCode;
    }

    /// <summary>O que o Worker faria com cada pedido ainda não enviado. Devolve os tokens dos links, na ordem.</summary>
    private async Task<List<string>> RunWorker()
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"update outbox_messages set sent_at = now() where sent_at is null and type = '{RecuperacaoDeSenhaSolicitada.TypeName}' returning payload::text",
            connection);
        var payloads = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                payloads.Add(reader.GetString(0));

        var before = emails.Sent.Count;
        foreach (var payload in payloads.OrderBy(p => p, StringComparer.Ordinal))
            await Send(JsonSerializer.Deserialize<RecuperacaoDeSenhaSolicitada>(payload, JsonSerializerOptions.Web)!);
        return [.. emails.Sent.Skip(before).Select(TokenOf)];
    }

    private async Task Send(RecuperacaoDeSenhaSolicitada requested)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IRequestHandler<SendPasswordResetEmail, Result>>();
        Assert.True((await handler.Handle(new SendPasswordResetEmail(requested.RequestId, requested.UserId), default)).IsSuccess);
    }

    private static string TokenOf(EmailMessage email)
    {
        const string prefix = "http://app.test/redefinir-senha?token=";
        var start = email.Text.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(start >= 0, "O e-mail não tem o link.");
        var end = email.Text.IndexOfAny([' ', '\n', '\r'], start);
        return Uri.UnescapeDataString(email.Text[(start + prefix.Length)..(end < 0 ? email.Text.Length : end)]);
    }

    private async Task<HttpResponseMessage> Confirm(string token, string newPassword = NewPassword)
    {
        using var client = Factory.CreateClient();
        return await client.PostAsJsonAsync("/api/auth/password-reset/confirm", new { token, newPassword });
    }

    private async Task<HttpStatusCode> Login(string password)
    {
        using var client = Factory.CreateBrowserClient();
        return (await client.PostAsJsonAsync("/api/auth/login", new { email = "ana@example.com", password })).StatusCode;
    }

    private static async Task<string> Code(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task The_answer_is_the_same_whether_the_account_exists_or_not()
    {
        using var _ = await Registered();

        Assert.Equal(HttpStatusCode.Accepted, await RequestReset("ninguem@example.com"));
        Assert.Equal(0L, await Scalar<long>("select count(*) from outbox_messages where type like 'recuperacao%'"));

        Assert.Equal(HttpStatusCode.Accepted, await RequestReset("ana@example.com"));
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'password_reset_requested'"));
        // R-06.7: só ids na mensagem.
        var payload = await Scalar<string>("select payload::text from outbox_messages where type like 'recuperacao%'");
        Assert.Equal(["requestId", "type", "userId"],
            JsonDocument.Parse(payload).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_link_changes_the_password_once_and_closes_every_session()
    {
        using var client = await Registered();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/auth/refresh", null)).StatusCode); // sessão aberta

        await RequestReset();
        var token = Assert.Single(await RunWorker());
        var email = Assert.Single(emails.Sent);
        Assert.Equal(PasswordResetEmail.Subject, email.Subject);
        Assert.Contains("Ana", email.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Silva", email.Text, StringComparison.Ordinal);
        Assert.Equal(64, (await Scalar<string>("select token_hash from password_reset_tokens")).Length);
        Assert.Equal(0L, await Scalar<long>($"select count(*) from password_reset_tokens where token_hash = '{token}'"));

        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(token)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Login(ValidPassword));
        Assert.Equal(HttpStatusCode.OK, await Login(NewPassword));
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'password_reset'"));

        var again = await Confirm(token, "outrasenha2028");
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("auth.reset_link_invalid", await Code(again));
    }

    [Fact]
    public async Task An_expired_link_does_not_work()
    {
        using var _ = await Registered();
        await RequestReset();
        var token = Assert.Single(await RunWorker());
        Assert.Equal(1800d, await Scalar<double>("select extract(epoch from expires_at - created_at)::float8 from password_reset_tokens"), 0);

        await Execute("update password_reset_tokens set expires_at = now() - interval '1 second'");

        var response = await Confirm(token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("auth.reset_link_invalid", await Code(response));
        Assert.Equal(HttpStatusCode.OK, await Login(ValidPassword));
    }

    [Fact]
    public async Task A_newer_request_replaces_the_older_link()
    {
        using var _ = await Registered();
        await RequestReset();
        await RequestReset();
        var tokens = await RunWorker();
        Assert.Equal(2, tokens.Count);

        var old = await Confirm(tokens[0]);
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        Assert.Equal("auth.reset_link_invalid", await Code(old));
        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(tokens[1])).StatusCode);
    }

    [Fact]
    public async Task An_invented_link_gets_the_same_answer_as_a_used_one()
    {
        var response = await Confirm("um-token-que-nao-existe");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("auth.reset_link_invalid", await Code(response));
    }

    [Fact]
    public async Task A_weak_new_password_is_rejected_and_the_link_still_works()
    {
        using var _ = await Registered();
        await RequestReset();
        var token = Assert.Single(await RunWorker());

        var weak = await Confirm(token, "curta");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        using (var problem = JsonDocument.Parse(await weak.Content.ReadAsStringAsync()))
            Assert.Contains(problem.RootElement.GetProperty("errors").EnumerateObject(), e => e.Name.Equals("newPassword", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(token)).StatusCode);
    }

    [Fact]
    public async Task A_retry_after_the_email_failed_sends_a_new_link_for_the_same_request()
    {
        using var _ = await Registered();
        await RequestReset();
        var requested = JsonSerializer.Deserialize<RecuperacaoDeSenhaSolicitada>(
            await Scalar<string>("select payload::text from outbox_messages where type like 'recuperacao%'"), JsonSerializerOptions.Web)!;

        emails.Fail = true;
        await using (var scope = Factory.Services.CreateAsyncScope())
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
                .GetRequiredService<IRequestHandler<SendPasswordResetEmail, Result>>()
                .Handle(new SendPasswordResetEmail(requested.RequestId, requested.UserId), default));
        var firstHash = await Scalar<string>("select token_hash from password_reset_tokens");

        emails.Fail = false;
        await Send(requested);
        var token = TokenOf(Assert.Single(emails.Sent));

        Assert.Equal(1L, await Scalar<long>("select count(*) from password_reset_tokens"));
        Assert.NotEqual(firstHash, await Scalar<string>("select token_hash from password_reset_tokens"));
        Assert.Equal(HttpStatusCode.NoContent, (await Confirm(token)).StatusCode);
    }

    [Fact]
    public async Task Each_account_gets_at_most_three_requests_every_fifteen_minutes()
    {
        using var _ = await Registered();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Accepted, await RequestReset());

        Assert.Equal(3L, await Scalar<long>("select count(*) from outbox_messages where type like 'recuperacao%'"));
    }

    private async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>Limite por IP do pedido de recuperação: o mesmo 429 do login.</summary>
public sealed class PasswordResetRateLimitTests(PostgresFixture database) : IntegrationTest(database)
{
    protected override StartTIApiFactory CreateFactory() => new(Database.ConnectionString,
        settings: new Dictionary<string, string> { ["RateLimiting:PasswordReset:PermitLimit"] = "2" });

    [Fact]
    public async Task Too_many_requests_from_the_same_address_get_429()
    {
        using var client = Factory.CreateClient();
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/auth/password-reset", new { email = "x@example.com" })).StatusCode);

        var blocked = await client.PostAsJsonAsync("/api/auth/password-reset", new { email = "x@example.com" });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }
}
