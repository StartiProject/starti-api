using System.Net;
using System.Net.Http.Json;
using StartTI.Api.Controllers;

namespace StartTI.Api.Tests;

/// <summary>App nativo: o token de renovação viaja no corpo, nunca em cookie (ADR 0015).</summary>
public sealed class NativeSessionTests(PostgresFixture database) : IntegrationTest(database)
{
    private static readonly Uri Register = new("/api/auth/register", UriKind.Relative);
    private static readonly Uri Login = new("/api/auth/login", UriKind.Relative);
    private static readonly Uri Refresh = new("/api/auth/refresh", UriKind.Relative);
    private static readonly Uri Logout = new("/api/auth/logout", UriKind.Relative);

    [Fact]
    public async Task Login_returns_the_refresh_token_in_the_body_and_sets_no_cookie()
    {
        await Factory.CreateBrowserClient().PostAsJsonAsync(Register, RegisterBody());
        var app = NativeClient();

        var response = await app.PostAsJsonAsync(Login, new { email = "ana@example.com", password = ValidPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var auth = await ReadAuth(response);
        Assert.False(string.IsNullOrWhiteSpace(auth.RefreshToken));
        Assert.NotNull(auth.RefreshTokenExpiresAt);
    }

    [Fact]
    public async Task Browser_responses_never_carry_the_refresh_token()
    {
        var response = await Factory.CreateBrowserClient().PostAsJsonAsync(Register, RegisterBody());

        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("refreshToken", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_with_the_body_rotates_the_token()
    {
        var app = NativeClient();
        var first = await ReadAuth(await app.PostAsJsonAsync(Register, RegisterBody()));

        var response = await app.PostAsJsonAsync(Refresh, new { refreshToken = first.RefreshToken });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await ReadAuth(response);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.Equal(1L, await Scalar<long>("select count(*) from refresh_tokens where revoked_at is null"));
    }

    [Fact]
    public async Task Reusing_a_rotated_token_revokes_the_session()
    {
        var app = NativeClient();
        var first = await ReadAuth(await app.PostAsJsonAsync(Register, RegisterBody()));
        var second = await ReadAuth(await app.PostAsJsonAsync(Refresh, new { refreshToken = first.RefreshToken }));

        var reuse = await app.PostAsJsonAsync(Refresh, new { refreshToken = first.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await app.PostAsJsonAsync(Refresh, new { refreshToken = second.RefreshToken })).StatusCode);
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'refresh_reuse_detected'"));
    }

    [Fact]
    public async Task Logout_with_the_body_revokes_the_token()
    {
        var app = NativeClient();
        var auth = await ReadAuth(await app.PostAsJsonAsync(Register, RegisterBody()));

        Assert.Equal(HttpStatusCode.NoContent,
            (await app.PostAsJsonAsync(Logout, new { refreshToken = auth.RefreshToken })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await app.PostAsJsonAsync(Refresh, new { refreshToken = auth.RefreshToken })).StatusCode);
        Assert.Equal(1L, await Scalar<long>("select count(*) from audit_events where type = 'logout'"));
    }

    [Fact]
    public async Task Refresh_without_a_body_is_unauthorized()
    {
        var response = await NativeClient().PostAsync(Refresh, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private HttpClient NativeClient()
    {
        var client = Factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        client.DefaultRequestHeaders.Add("X-StartTI-Client", "native");
        return client;
    }
}
