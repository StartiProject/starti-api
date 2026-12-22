namespace StartTI.Domain.Recommendations;

/// <summary>Uma trilha do catálogo, com o peso de cada dimensão do perfil (os pesos somam 1).</summary>
public sealed record Trail(string Id, string Name, string Description, IReadOnlyDictionary<string, decimal> Weights);

/// <summary>Catálogo curado de trilhas (ADR 0010). A ordem do arquivo decide os empates.</summary>
public sealed record TrailCatalog(string Version, IReadOnlyList<Trail> Trails)
{
    public Trail? Find(string trailId) => Trails.FirstOrDefault(t => t.Id == trailId);
}

/// <summary>Regras que um catálogo precisa cumprir para ser publicado. Rodam ao subir e nos testes, contra o arquivo real.</summary>
public static class TrailCatalogRules
{
    public static IReadOnlyList<string> Validate(TrailCatalog catalog, IEnumerable<string> dimensionIds)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var dimensions = dimensionIds.ToHashSet(StringComparer.Ordinal);
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(catalog.Version))
            errors.Add("O catálogo precisa de uma versão.");
        if (catalog.Trails.Count == 0)
            errors.Add("Declare pelo menos uma trilha.");

        foreach (var id in catalog.Trails.GroupBy(t => t.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
            errors.Add($"Trilha '{id}' repetida.");

        foreach (var trail in catalog.Trails)
        {
            var where = $"Trilha '{trail.Id}'";
            if (string.IsNullOrWhiteSpace(trail.Id))
                errors.Add("Trilha sem id.");
            if (string.IsNullOrWhiteSpace(trail.Name))
                errors.Add($"{where} não tem nome.");
            if (string.IsNullOrWhiteSpace(trail.Description))
                errors.Add($"{where} não tem descrição.");
            if (trail.Weights.Count < 2)
                errors.Add($"{where} precisa de pelo menos duas dimensões, para o porquê da recomendação.");

            foreach (var (dimension, weight) in trail.Weights)
            {
                if (!dimensions.Contains(dimension))
                    errors.Add($"{where} usa a dimensão desconhecida '{dimension}'.");
                if (weight <= 0)
                    errors.Add($"{where} tem peso não positivo em '{dimension}'.");
            }

            var sum = trail.Weights.Values.Sum();
            if (sum != 1m)
                errors.Add($"{where}: os pesos somam {sum.ToString(System.Globalization.CultureInfo.InvariantCulture)}, e precisam somar 1.");
        }

        return errors;
    }
}
