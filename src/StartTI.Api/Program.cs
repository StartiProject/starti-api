using System.Globalization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Formatting.Compact;
using StartTI.Api.Auth;
using StartTI.Api.Configuration;
using StartTI.Api.Logging;
using StartTI.Application;
using StartTI.Application.Abstractions;
using StartTI.Application.Messaging;
using StartTI.Application.Users;
using StartTI.Infrastructure;
using StartTI.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((services, logger) =>
{
    logger.ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.With<SensitiveDataEnricher>();

    // Em desenvolvimento, texto legível; nos outros ambientes, JSON (um evento por linha) para agregadores de log.
    if (builder.Environment.IsDevelopment())
        logger.WriteTo.Console(
            outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
            formatProvider: CultureInfo.InvariantCulture);
    else
        logger.WriteTo.Console(new RenderedCompactJsonFormatter());
});

builder.Services
    .AddApplication(builder.Configuration)
    .AddInfrastructure(builder.Configuration)
    .AddPersistence(builder.Configuration);

builder.Services.AddSingleton<IApplicationInfo, ApplicationInfo>();
builder.Services.AddStartTIAuthentication(builder.Environment);
builder.Services.AddStartTIRateLimiting(builder.Configuration);
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

// Em produção o front é servido pelo mesmo domínio (proxy do nginx), então o CORS só libera origens configuradas.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

// Atrás do nginx, o IP real do cliente vem no X-Forwarded-For. Só ligar quando a API não estiver exposta
// diretamente; senão qualquer um forja o cabeçalho e escapa do rate limiting.
if (builder.Configuration.GetValue<bool>("ReverseProxy:TrustForwardedHeaders"))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: [HealthTags.Ready]);

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// Perfil de curadoria por configuração (ADR 0016): promove as contas existentes da lista, se houver.
if (app.Configuration.GetSection("Curatorship:Emails").GetChildren().Any())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ISender>().Send(new GrantConfiguredCurators());
}

if (app.Configuration.GetValue<bool>("ReverseProxy:TrustForwardedHeaders"))
    app.UseForwardedHeaders();

app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();

// live: o processo responde. ready: o processo e as dependências (banco) estão prontos.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(HealthTags.Ready) });

await app.RunAsync();

/// <summary>Exposto para os testes de integração (WebApplicationFactory).</summary>
public partial class Program;
