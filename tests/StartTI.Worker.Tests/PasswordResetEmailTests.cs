using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StartTI.Application;
using StartTI.Application.Abstractions;
using StartTI.Application.Auth;
using StartTI.Application.Events;
using StartTI.Domain.Users;
using StartTI.Infrastructure;
using StartTI.Messaging.RabbitMq;
using StartTI.Persistence;
using StartTI.Worker.Consumers;

namespace StartTI.Worker.Tests;

/// <summary>T10: o e-mail de recuperação sai pelo Worker para um SMTP real (Mailpit), e o retry depois de uma falha manda um link novo.</summary>
[Collection(WorkerTestGroup.Name)]
public sealed partial class PasswordResetEmailTests(WorkerFixture fixture) : IAsyncLifetime, IDisposable
{
    private readonly HttpClient mailpit = new(new HttpClientHandler { UseProxy = false }) { BaseAddress = fixture.MailpitApi };

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        await mailpit.DeleteAsync(new Uri("messages", UriKind.Relative));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => mailpit.Dispose();

    private ServiceProvider Worker(Dictionary<string, string?>? overrides = null) =>
        fixture.Services(overrides ?? new Dictionary<string, string?>(),
            (s, configuration) => s.AddContent(configuration).AddEmail(configuration).AddAppOptions(configuration).AddConsumers());

    /// <summary>Uma conta e o pedido de recuperação na outbox, como o RequestPasswordReset deixa.</summary>
    private static async Task<(RecuperacaoDeSenhaSolicitada Requested, string Email)> Requested(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = User.Register("Ana Silva", Email.FromTrusted(email), "hash", "2027-01", DateTimeOffset.UtcNow).Value!;
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Add(user);
        var requested = new RecuperacaoDeSenhaSolicitada(Guid.CreateVersion7(), user.Id);
        scope.ServiceProvider.GetRequiredService<IOutbox>().Add(requested);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);
        return (requested, email);
    }

    private static IncomingMessage AsMessage(Guid messageId, RecuperacaoDeSenhaSolicitada requested) =>
        new(messageId, requested.Type, DateTimeOffset.UtcNow, 0, JsonSerializer.SerializeToElement(requested, JsonSerializerOptions.Web));

    private static async Task Handle(ServiceProvider services, IncomingMessage message)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PasswordResetConsumer>().HandleAsync(message, default);
    }

    private async Task<List<JsonElement>> Messages()
    {
        using var list = JsonDocument.Parse(await mailpit.GetStringAsync(new Uri("messages", UriKind.Relative)));
        return [.. list.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.Clone())];
    }

    private async Task<List<JsonElement>> WaitForMessages(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var messages = await Messages();
            if (messages.Count >= count)
                return messages;
            Assert.True(DateTime.UtcNow < deadline, $"Esperava {count} e-mail(s) no Mailpit, chegaram {messages.Count}.");
            await Task.Delay(100);
        }
    }

    /// <summary>O token do link no texto do e-mail.</summary>
    private async Task<string> TokenIn(JsonElement message)
    {
        var full = await mailpit.GetFromJsonAsync<JsonElement>(new Uri($"message/{message.GetProperty("ID").GetString()}", UriKind.Relative));
        var match = LinkPattern().Match(full.GetProperty("Text").GetString()!);
        Assert.True(match.Success, "O e-mail não tem o link.");
        return Uri.UnescapeDataString(match.Groups["token"].Value);
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [GeneratedRegex(@"http://app\.test/redefinir-senha\?token=(?<token>\S+)")]
    private static partial Regex LinkPattern();

    [Fact]
    public async Task The_request_in_the_outbox_becomes_an_email_with_a_link_that_matches_the_stored_token()
    {
        await using var services = Worker();
        var (requested, email) = await Requested(services);
        var hosts = services.GetServices<IHostedService>().ToList();
        foreach (var host in hosts)
            await host.StartAsync(default);
        List<JsonElement> messages;
        try
        {
            messages = await WaitForMessages(1);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (await fixture.Scalar<long>($"select count(*) from inbox_messages where consumer = '{Topology.PasswordReset.Name}'") == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "A inbox não foi gravada depois do envio.");
                await Task.Delay(100);
            }
        }
        finally
        {
            foreach (var host in hosts)
                await host.StopAsync(default);
        }

        var message = Assert.Single(messages);
        Assert.Equal(PasswordResetEmail.Subject, message.GetProperty("Subject").GetString());
        Assert.Equal(email, message.GetProperty("To")[0].GetProperty("Address").GetString());

        // O link funciona na T9: o hash do token do e-mail é o que está no banco, válido e não usado.
        var token = await TokenIn(message);
        Assert.Equal(Hash(token), await fixture.Scalar<string>($"select token_hash from password_reset_tokens where request_id = '{requested.RequestId}'"));
        Assert.True(await fixture.Scalar<bool>("select used_at is null and expires_at > now() from password_reset_tokens"));
    }

    [Fact]
    public async Task After_an_smtp_failure_the_retry_sends_a_new_link_and_a_repeat_sends_nothing()
    {
        await using var offline = Worker(new Dictionary<string, string?> { ["Smtp:Port"] = "1" });
        var (requested, _) = await Requested(offline);
        var message = AsMessage(Guid.CreateVersion7(), requested);

        await Assert.ThrowsAnyAsync<Exception>(() => Handle(offline, message));
        Assert.Equal(0L, await fixture.Scalar<long>("select count(*) from inbox_messages"));
        var firstHash = await fixture.Scalar<string>("select token_hash from password_reset_tokens");
        Assert.Empty(await Messages());

        await using var online = Worker();
        await Handle(online, message);
        var token = await TokenIn(Assert.Single(await WaitForMessages(1)));

        Assert.Equal(1L, await fixture.Scalar<long>("select count(*) from password_reset_tokens"));
        var hash = await fixture.Scalar<string>("select token_hash from password_reset_tokens");
        Assert.NotEqual(firstHash, hash);
        Assert.Equal(Hash(token), hash);
        Assert.Equal(1L, await fixture.Scalar<long>("select count(*) from inbox_messages"));

        await Handle(online, message); // a mesma mensagem de novo: a inbox impede outro e-mail
        await Task.Delay(300);
        Assert.Single(await Messages());
    }
}
