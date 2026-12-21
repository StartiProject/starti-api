using System.Net.Http.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using StartTI.Api.Controllers;

namespace StartTI.Api.Tests;

/// <summary>Perfil de curadoria concedido por configuração (ADR 0016, US-18).</summary>
public sealed class CuratorshipTests(PostgresFixture database) : IntegrationTest(database)
{
    private const string CuratorEmail = "cura@example.com";
    private static readonly Uri Register = new("/api/auth/register", UriKind.Relative);
    private static readonly Uri Me = new("/api/me", UriKind.Relative);

    protected override StartTIApiFactory CreateFactory() => WithCurators(CuratorEmail);

    [Fact]
    public async Task A_listed_email_registers_as_curator_with_the_role_in_the_token()
    {
        var client = Factory.CreateBrowserClient();

        var auth = await ReadAuth(await client.PostAsJsonAsync(Register, RegisterBody(email: CuratorEmail)));

        Assert.Equal("curator", auth.User.Role);
        Assert.Equal("curator", new JsonWebToken(auth.AccessToken).GetClaim("role").Value);
        UseBearer(client, auth.AccessToken);
        Assert.Equal("curator", (await client.GetFromJsonAsync<UserResponse>(Me))!.Role);
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'role_granted'"));
    }

    [Fact]
    public async Task Other_accounts_are_members()
    {
        var auth = await ReadAuth(await Factory.CreateBrowserClient().PostAsJsonAsync(Register, RegisterBody()));

        Assert.Equal("member", auth.User.Role);
        Assert.Equal("member", new JsonWebToken(auth.AccessToken).GetClaim("role").Value);
        Assert.Equal("member", await Scalar<string>("select role from users"));
    }

    [Fact]
    public async Task Existing_accounts_are_promoted_when_the_api_starts()
    {
        await Factory.CreateBrowserClient().PostAsJsonAsync(Register, RegisterBody(email: "bia@example.com", name: "Bia Souza"));
        Assert.Equal("member", await Scalar<string>("select role from users"));

        await using (var restarted = WithCurators("BIA@example.com"))
            _ = restarted.Server;

        Assert.Equal("curator", await Scalar<string>("select role from users"));
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'role_granted'"));

        // Idempotente: subir de novo não registra outra concessão.
        await using (var again = WithCurators("bia@example.com"))
            _ = again.Server;
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'role_granted'"));
    }

    private StartTIApiFactory WithCurators(string email) =>
        new(Database.ConnectionString, settings: new Dictionary<string, string> { ["Curatorship:Emails:0"] = email });
}
