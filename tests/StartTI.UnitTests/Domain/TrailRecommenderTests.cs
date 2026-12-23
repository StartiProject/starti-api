using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;

namespace StartTI.UnitTests.Domain;

/// <summary>Regra da recomendação (US-23): mínimo de 60, no máximo 3, perfil equilibrado, empate e porquê.</summary>
public sealed class TrailRecommenderTests
{
    private static readonly Dimension[] Dimensions =
    [
        new("logica", "Lógica", ""), new("visual", "Visual", ""), new("pessoas", "Pessoas", ""),
        new("dados", "Dados", ""), new("qualidade", "Qualidade", ""),
    ];

    private static Trail Trail(string id, params (string Dimension, decimal Weight)[] weights) =>
        new(id, $"Trilha {id}", $"Descrição {id}", weights.ToDictionary(w => w.Dimension, w => w.Weight));

    private static readonly TrailCatalog Catalog = new("teste-v1",
    [
        Trail("back-end", ("logica", 0.6m), ("dados", 0.2m), ("qualidade", 0.2m)),
        Trail("front-end", ("logica", 0.4m), ("visual", 0.4m), ("qualidade", 0.2m)),
        Trail("dados", ("logica", 0.3m), ("dados", 0.6m), ("qualidade", 0.1m)),
        Trail("ux", ("visual", 0.6m), ("pessoas", 0.3m), ("qualidade", 0.1m)),
    ]);

    private static DiagnosticProfile Profile(int logica, int visual, int pessoas, int dados, int qualidade) =>
        new(new Dictionary<string, int>
        {
            ["logica"] = logica, ["visual"] = visual, ["pessoas"] = pessoas, ["dados"] = dados, ["qualidade"] = qualidade,
        }, []);

    private static TrailRecommendation Recommend(DiagnosticProfile profile) =>
        TrailRecommender.Recommend(Catalog, Dimensions, profile);

    [Fact]
    public void Affinity_is_the_weighted_sum_of_the_scores()
    {
        var result = Recommend(Profile(logica: 90, visual: 10, pessoas: 10, dados: 50, qualidade: 70));

        // back-end: 0,6×90 + 0,2×50 + 0,2×70 = 54 + 10 + 14 = 78
        Assert.Equal(78, result.Trails.Single(t => t.TrailId == "back-end").Affinity);
    }

    [Fact]
    public void Only_trails_with_at_least_60_enter_from_highest_to_lowest()
    {
        // back-end 78, front-end 54, dados 64, ux 20
        var result = Recommend(Profile(logica: 90, visual: 10, pessoas: 10, dados: 50, qualidade: 70));

        Assert.False(result.Balanced);
        Assert.Equal(["back-end", "dados"], result.Trails.Select(t => t.TrailId));
    }

    [Fact]
    public void Exactly_60_is_enough()
    {
        // ux: 0,6×60 + 0,3×60 + 0,1×60 = 60
        var result = Recommend(Profile(logica: 0, visual: 60, pessoas: 60, dados: 0, qualidade: 60));

        Assert.Contains(result.Trails, t => t.TrailId == "ux" && t.Affinity == 60);
    }

    [Fact]
    public void At_most_three_trails_even_when_more_pass()
    {
        var result = Recommend(Profile(100, 100, 100, 100, 100));

        Assert.Equal(3, result.Trails.Count);
        Assert.All(result.Trails, t => Assert.Equal(100, t.Affinity));
    }

    [Fact]
    public void A_tie_keeps_the_catalog_order()
    {
        var result = Recommend(Profile(100, 100, 100, 100, 100));

        Assert.Equal(["back-end", "front-end", "dados"], result.Trails.Select(t => t.TrailId));
    }

    [Fact]
    public void When_nothing_reaches_60_only_the_highest_goes_as_a_balanced_profile()
    {
        // back-end 50, front-end 50, dados 50, ux 50 → empate, vence a primeira do catálogo
        var result = Recommend(Profile(50, 50, 50, 50, 50));

        Assert.True(result.Balanced);
        Assert.Equal("back-end", Assert.Single(result.Trails).TrailId);
    }

    [Fact]
    public void The_reasons_are_the_two_dimensions_that_contributed_most_with_name_and_score()
    {
        // dados: lógica 0,3×40 = 12; dados 0,6×90 = 54; qualidade 0,1×80 = 8
        var result = Recommend(Profile(logica: 40, visual: 0, pessoas: 0, dados: 90, qualidade: 80));
        var dados = result.Trails.Single(t => t.TrailId == "dados");

        Assert.Equal([new RecommendationReason("dados", "Dados", 90), new RecommendationReason("logica", "Lógica", 40)], dados.Reasons);
        Assert.Equal("Trilha dados", dados.Name);
        Assert.Equal("Descrição dados", dados.Description);
    }

    [Fact]
    public void Reasons_that_contribute_the_same_follow_the_questionnaire_order()
    {
        var result = Recommend(Profile(0, 0, 0, 0, 0));

        Assert.Equal(["logica", "dados"], result.Trails.Single().Reasons.Select(r => r.DimensionId));
    }
}
