using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using StartTI.Infrastructure.Auth;

namespace StartTI.Api.Auth;

internal static class AuthConfiguration
{
    public const string LoginRateLimitPolicy = "login";
    public const string PasswordResetRateLimitPolicy = "password-reset";

    public static IServiceCollection AddStartTIAuthentication(this IServiceCollection services, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            // Em desenvolvimento, sem chave configurada, gera uma por execução. Os tokens de acesso caducam ao
            // reiniciar, mas a sessão volta sozinha pelo token de renovação, que fica no banco.
            services.PostConfigure<JwtOptions>(o =>
            {
                if (string.IsNullOrEmpty(o.SigningKey))
                    o.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
            });
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = SigningKeys.FromSecret(jwt.SigningKey),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = "name",
                    ClockSkew = TimeSpan.FromSeconds(30),
                };
            });
        services.AddAuthorization();

        return services;
    }

    public static IServiceCollection AddStartTIRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimiting:Login:PermitLimit", 5);
        var resetPermitLimit = configuration.GetValue("RateLimiting:PasswordReset:PermitLimit", 5);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                var problem = new ProblemDetails
                {
                    Title = "Muitas tentativas, aguarde um minuto.",
                    Status = StatusCodes.Status429TooManyRequests,
                };
                problem.Extensions["code"] = "auth.too_many_attempts";
                await context.HttpContext.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", cancellationToken).ConfigureAwait(false);
            };

            options.AddPolicy(LoginRateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

            // Por IP, numa janela mais longa que a do login. O limite por conta fica no caso de uso, que conhece a conta
            // sem revelar se ela existe.
            options.AddPolicy(PasswordResetRateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = resetPermitLimit,
                    Window = TimeSpan.FromMinutes(15),
                    QueueLimit = 0,
                }));
        });

        return services;
    }
}
