using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StartTI.Api.Auth;
using StartTI.Api.Http;
using StartTI.Application.Auth;
using StartTI.Application.Messaging;

namespace StartTI.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(ISender sender) : ControllerBase
{
    /// <summary>Cria a conta, registra o aceite dos termos e já inicia a sessão.</summary>
    [HttpPost("register")]
    [EnableRateLimiting(AuthConfiguration.LoginRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(request.ToCommand(), cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, StartSession(result.Value))
            : this.ToProblem(result.Error);
    }

    [HttpPost("login")]
    [EnableRateLimiting(AuthConfiguration.LoginRateLimitPolicy)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new LoginUser(request.Email ?? string.Empty, request.Password ?? string.Empty), cancellationToken);
        return result.IsSuccess ? StartSession(result.Value) : this.ToProblem(result.Error);
    }

    /// <summary>
    /// Troca o token de renovação por um novo e devolve um token de acesso novo. Na web o token vem do cookie;
    /// no app nativo (<c>X-StartTI-Client: native</c>), do corpo (ADR 0015).
    /// </summary>
    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Refresh(CancellationToken cancellationToken)
    {
        var token = await ReadRefreshTokenAsync(cancellationToken);
        var result = await sender.Send(new RefreshSession(token), cancellationToken);
        if (result.IsSuccess)
            return StartSession(result.Value);

        if (!NativeClient.IsNative(Request))
            RefreshCookie.Delete(Response);
        return this.ToProblem(result.Error);
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        await sender.Send(new LogoutUser(await ReadRefreshTokenAsync(cancellationToken)), cancellationToken);
        if (!NativeClient.IsNative(Request))
            RefreshCookie.Delete(Response);
        return NoContent();
    }

    /// <summary>
    /// Pede o e-mail de recuperação de senha (US-30). Responde sempre 202, exista a conta ou não, para não revelar
    /// quem tem conta. O e-mail sai pelo Worker.
    /// </summary>
    [HttpPost("password-reset")]
    [EnableRateLimiting(AuthConfiguration.PasswordResetRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestPasswordReset(PasswordResetRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RequestPasswordReset(request.Email ?? string.Empty), cancellationToken);
        return result.IsSuccess ? Accepted() : this.ToProblem(result.Error);
    }

    /// <summary>Troca a senha com o token do link e encerra todas as sessões da conta (US-30).</summary>
    [HttpPost("password-reset/confirm")]
    [EnableRateLimiting(AuthConfiguration.PasswordResetRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ConfirmPasswordReset(PasswordResetConfirmRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ResetPassword(request.Token ?? string.Empty, request.NewPassword ?? string.Empty), cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error);
    }

    private AuthResponse StartSession(AuthResult session)
    {
        if (NativeClient.IsNative(Request))
            return AuthResponse.ForNative(session);

        RefreshCookie.Write(Response, session.RefreshToken, session.RefreshTokenExpiresAt);
        return AuthResponse.From(session);
    }

    private async Task<string?> ReadRefreshTokenAsync(CancellationToken cancellationToken)
    {
        if (!NativeClient.IsNative(Request))
            return RefreshCookie.Read(Request);

        if (Request.ContentLength is 0 || !Request.HasJsonContentType())
            return null;

        try
        {
            var body = await Request.ReadFromJsonAsync<RefreshTokenRequest>(cancellationToken);
            return body?.RefreshToken;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>Corpo de <c>refresh</c> e <c>logout</c> no app nativo (ADR 0015).</summary>
public sealed record RefreshTokenRequest(string? RefreshToken);

public sealed record RegisterRequest(string? Name, string? Email, string? Password, bool IsAdult, string? AcceptedTermsVersion)
{
    internal RegisterUser ToCommand() =>
        new(Name ?? string.Empty, Email ?? string.Empty, Password ?? string.Empty, IsAdult, AcceptedTermsVersion ?? string.Empty);
}

public sealed record LoginRequest(string? Email, string? Password);

public sealed record PasswordResetRequest(string? Email);

public sealed record PasswordResetConfirmRequest(string? Token, string? NewPassword)
{
    public override string ToString() => nameof(PasswordResetConfirmRequest);
}

/// <summary>
/// <c>pendingTermsVersion</c> vem preenchido quando a pessoa precisa aceitar uma versão nova dos termos.
/// <c>role</c> é <c>member</c> ou <c>curator</c> (ADR 0016).
/// </summary>
public sealed record UserResponse(Guid Id, string Name, string Email, string? PendingTermsVersion, string Role)
{
    internal static UserResponse From(AuthenticatedUser user) =>
        new(user.Id, user.Name, user.Email, user.PendingTermsVersion, user.Role);
}

/// <summary>
/// Sessão para o front. Na web, o token de renovação não aparece aqui: vai só no cookie HttpOnly. No app nativo,
/// vem em <c>refreshToken</c> e o app o guarda no armazenamento seguro do aparelho (ADR 0015).
/// </summary>
public sealed record AuthResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    UserResponse User,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RefreshToken = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RefreshTokenExpiresAt = null)
{
    internal static AuthResponse From(AuthResult session) =>
        new(session.AccessToken, session.AccessTokenExpiresAt, UserResponse.From(session.User));

    internal static AuthResponse ForNative(AuthResult session) =>
        From(session) with { RefreshToken = session.RefreshToken, RefreshTokenExpiresAt = session.RefreshTokenExpiresAt };

    public override string ToString() => $"AuthResponse {{ User = {User.Id} }}";
}
