using Microsoft.Extensions.Hosting;
using StartTI.Application.Diagnostics;
using StartTI.Application.Recommendations;

namespace StartTI.Infrastructure.Content;

/// <summary>Carrega o conteúdo curado ao subir a API e o Worker: arquivo inválido derruba a inicialização, não a primeira requisição.</summary>
internal sealed class ContentWarmup(IQuestionnaireCatalog catalog, ITrailCatalog trails) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = catalog.Current;
        _ = trails.Current;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
