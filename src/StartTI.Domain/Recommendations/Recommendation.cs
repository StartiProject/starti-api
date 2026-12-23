using StartTI.Domain.Common;

namespace StartTI.Domain.Recommendations;

public static class RecommendationErrors
{
    public static readonly Error NotReady = new("recommendation.not_ready",
        "Ainda não há trilhas recomendadas. Conclua o diagnóstico e aguarde alguns segundos.", ErrorType.NotFound);

    public const string TrailNotRecommended = "Escolha uma das trilhas da sua recomendação.";
}

/// <summary>
/// As trilhas recomendadas a partir de um diagnóstico concluído (US-23). Uma por diagnóstico; refazer o diagnóstico gera
/// outra, e a anterior continua guardada.
/// </summary>
public sealed class Recommendation : Entity
{
    private Recommendation() { }

    private Recommendation(Guid userId, Guid diagnosticId, string catalogVersion, TrailRecommendation result)
    {
        UserId = userId;
        DiagnosticId = diagnosticId;
        CatalogVersion = catalogVersion;
        Trails = result.Trails;
        Balanced = result.Balanced;
    }

    public static Recommendation Create(Guid userId, Guid diagnosticId, TrailCatalog catalog, TrailRecommendation result)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(result);
        return new Recommendation(userId, diagnosticId, catalog.Version, result);
    }

    public Guid UserId { get; private set; }

    public Guid DiagnosticId { get; private set; }

    public string CatalogVersion { get; private set; } = string.Empty;

    public IReadOnlyList<RecommendedTrail> Trails { get; private set; } = [];

    public bool Balanced { get; private set; }

    public bool Contains(string trailId) => Trails.Any(t => t.TrailId == trailId);
}

/// <summary>
/// A trilha atual da pessoa (US-24). Uma por pessoa: trocar atualiza a linha. Refazer o diagnóstico não apaga a escolha.
/// </summary>
public sealed class TrailChoice
{
    private TrailChoice() { }

    private TrailChoice(Guid userId) => UserId = userId;

    public static TrailChoice For(Guid userId) => new(userId);

    public Guid UserId { get; private set; }

    public string TrailId { get; private set; } = string.Empty;

    public Guid RecommendationId { get; private set; }

    public DateTimeOffset ChosenAt { get; private set; }

    /// <summary>Escolhe uma trilha da recomendação. Devolve o erro de validação se ela não está lá.</summary>
    public Result Choose(Recommendation recommendation, string trailId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        if (!recommendation.Contains(trailId))
            return Result.Failure(Error.Validation("trailId", RecommendationErrors.TrailNotRecommended));

        TrailId = trailId;
        RecommendationId = recommendation.Id;
        ChosenAt = now;
        return Result.Success();
    }
}
