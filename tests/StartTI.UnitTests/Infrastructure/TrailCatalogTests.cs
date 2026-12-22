using StartTI.Domain.Recommendations;
using StartTI.Infrastructure.Content;

namespace StartTI.UnitTests.Infrastructure;

public sealed class TrailCatalogTests
{
    private static readonly string[] Dimensions = ["logica", "visual", "pessoas", "dados", "qualidade"];

    private static string Yaml(string trails) => $"""
        version: teste-v1
        trails:
        {trails}
        """;

    private static string Errors(string trails) =>
        Assert.Throws<InvalidOperationException>(() => YamlTrailCatalog.Parse(Yaml(trails), "teste.yaml", Dimensions)).Message;

    [Fact]
    public void Parses_a_valid_catalog_in_file_order()
    {
        var catalog = YamlTrailCatalog.Parse(Yaml("""
              - { id: b, name: B, description: Trilha B, weights: { logica: 0.7, dados: 0.3 } }
              - { id: a, name: A, description: Trilha A, weights: { visual: 0.5, pessoas: 0.5 } }
            """), "teste.yaml", Dimensions);

        Assert.Equal("teste-v1", catalog.Version);
        Assert.Equal(["b", "a"], catalog.Trails.Select(t => t.Id));
        Assert.Equal(0.7m, catalog.Find("b")!.Weights["logica"]);
    }

    [Fact]
    public void Weights_must_add_up_to_one()
    {
        Assert.Contains("somam 0.9", Errors("  - { id: a, name: A, description: D, weights: { logica: 0.6, dados: 0.3 } }"), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_unknown_dimensions_repeated_ids_and_missing_texts()
    {
        var errors = Errors("""
              - { id: a, name: A, description: D, weights: { logica: 0.5, sorte: 0.5 } }
              - { id: a, name: "", description: D, weights: { logica: 0.5, dados: 0.5 } }
            """);

        Assert.Contains("dimensão desconhecida 'sorte'", errors, StringComparison.Ordinal);
        Assert.Contains("Trilha 'a' repetida", errors, StringComparison.Ordinal);
        Assert.Contains("não tem nome", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trail_needs_two_dimensions_for_the_reasons()
    {
        Assert.Contains("pelo menos duas dimensões", Errors("  - { id: a, name: A, description: D, weights: { logica: 1 } }"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_property_is_an_error()
    {
        Assert.Throws<InvalidOperationException>(() => YamlTrailCatalog.Parse(Yaml(
            "  - { id: a, name: A, description: D, wieghts: { logica: 1 } }"), "teste.yaml", Dimensions));
    }

    /// <summary>O arquivo real do repositório, aprovado pelo Product Owner: o CI quebra se ele ficar inválido.</summary>
    [Fact]
    public void The_catalog_in_the_repository_is_valid()
    {
        var directory = Path.Combine(Path.GetDirectoryName(RepositoryContent.Diagnostico)!, "trilhas");
        var catalog = YamlTrailCatalog.Load(directory, "trilhas-v1", Dimensions).Current;

        Assert.Equal(["back-end", "front-end", "dados", "qualidade", "ux", "suporte", "produto"], catalog.Trails.Select(t => t.Id));
        Assert.Equal(0.6m, catalog.Find("dados")!.Weights["dados"]);
        Assert.Empty(TrailCatalogRules.Validate(catalog, Dimensions));
    }
}
