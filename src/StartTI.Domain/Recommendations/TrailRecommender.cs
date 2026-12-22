using StartTI.Domain.Diagnostics;

namespace StartTI.Domain.Recommendations;

/// <summary>Uma dimensão que explica a trilha, com o nome e a nota da pessoa (o "porquê").</summary>
public sealed record RecommendationReason(string DimensionId, string Name, int Score);

/// <summary>Uma trilha recomendada. Guarda nome e descrição como estavam, para a recomendação não mudar com o catálogo.</summary>
public sealed record RecommendedTrail(string TrailId, string Name, string Description, int Affinity, IReadOnlyList<RecommendationReason> Reasons);

/// <param name="Balanced">Nenhuma trilha chegou ao mínimo: vai só a de maior afinidade, com o aviso de perfil equilibrado.</param>
public sealed record TrailRecommendation(IReadOnlyList<RecommendedTrail> Trails, bool Balanced);

/// <summary>
/// Regra da recomendação (US-23), função pura. Afinidade de cada trilha = soma de peso × nota da dimensão, de 0 a 100.
/// Entram as de afinidade de pelo menos <see cref="MinimumAffinity"/>, da maior para a menor, no máximo
/// <see cref="MaximumTrails"/>; se nenhuma chega lá, só a maior, como perfil equilibrado. Empate segue a ordem do catálogo.
/// </summary>
public static class TrailRecommender
{
    public const int MinimumAffinity = 60;
    public const int MaximumTrails = 3;
    public const int ReasonsPerTrail = 2;

    public static TrailRecommendation Recommend(TrailCatalog catalog, IReadOnlyList<Dimension> dimensions, DiagnosticProfile profile)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(dimensions);
        ArgumentNullException.ThrowIfNull(profile);

        // OrderByDescending é estável: no empate, fica a ordem do catálogo.
        var ranked = catalog.Trails.Select(t => Score(t, dimensions, profile)).OrderByDescending(t => t.Affinity).ToList();
        var above = ranked.Where(t => t.Affinity >= MinimumAffinity).Take(MaximumTrails).ToList();

        return above.Count > 0
            ? new TrailRecommendation(above, Balanced: false)
            : new TrailRecommendation([ranked[0]], Balanced: true);
    }

    private static RecommendedTrail Score(Trail trail, IReadOnlyList<Dimension> dimensions, DiagnosticProfile profile)
    {
        var contributions = dimensions
            .Select((d, order) => (Dimension: d, Order: order,
                Weight: trail.Weights.GetValueOrDefault(d.Id), Score: profile.Scores.GetValueOrDefault(d.Id)))
            .Where(c => c.Weight > 0)
            .Select(c => (c.Dimension, c.Order, c.Score, Contribution: c.Weight * c.Score))
            .ToList();

        var affinity = (int)Math.Round(contributions.Sum(c => c.Contribution), MidpointRounding.AwayFromZero);
        var reasons = contributions
            .OrderByDescending(c => c.Contribution).ThenBy(c => c.Order)
            .Take(ReasonsPerTrail)
            .Select(c => new RecommendationReason(c.Dimension.Id, c.Dimension.Name, c.Score))
            .ToList();

        return new RecommendedTrail(trail.Id, trail.Name, trail.Description, affinity, reasons);
    }
}
