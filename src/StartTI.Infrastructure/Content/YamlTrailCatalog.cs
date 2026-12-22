using System.Globalization;
using StartTI.Application.Recommendations;
using StartTI.Domain.Recommendations;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StartTI.Infrastructure.Content;

/// <summary>
/// Lê os catálogos de <c>content/trilhas/*.yaml</c>, valida com <see cref="TrailCatalogRules"/> contra as dimensões do
/// questionário e guarda em memória. Qualquer erro impede o processo de subir.
/// </summary>
internal sealed class YamlTrailCatalog : ITrailCatalog
{
    private readonly Dictionary<string, TrailCatalog> _byVersion;

    private YamlTrailCatalog(Dictionary<string, TrailCatalog> byVersion, string currentVersion)
    {
        _byVersion = byVersion;
        Current = byVersion.TryGetValue(currentVersion, out var current)
            ? current
            : throw new InvalidOperationException(
                $"Recommendation:CurrentCatalogVersion '{currentVersion}' não existe. Disponíveis: {string.Join(", ", byVersion.Keys)}.");
    }

    public TrailCatalog Current { get; }

    public TrailCatalog? Find(string version) => _byVersion.GetValueOrDefault(version);

    public static YamlTrailCatalog Load(string directory, string currentVersion, IReadOnlyCollection<string> dimensionIds)
    {
        if (!Directory.Exists(directory))
            throw new InvalidOperationException($"Pasta de trilhas não encontrada: {directory}");

        var byVersion = new Dictionary<string, TrailCatalog>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.yaml").Order(StringComparer.Ordinal))
        {
            var catalog = Parse(File.ReadAllText(file), Path.GetFileName(file), dimensionIds);
            if (!byVersion.TryAdd(catalog.Version, catalog))
                throw new InvalidOperationException($"Versão '{catalog.Version}' repetida em {Path.GetFileName(file)}.");
        }

        return new YamlTrailCatalog(byVersion, currentVersion);
    }

    public static TrailCatalog Parse(string yaml, string source, IReadOnlyCollection<string> dimensionIds)
    {
        CatalogFile file;
        try
        {
            file = Deserializer.Deserialize<CatalogFile>(yaml) ?? throw new InvalidOperationException($"{source}: arquivo vazio.");
        }
        catch (YamlException e)
        {
            throw new InvalidOperationException($"{source}: YAML inválido na linha {e.Start.Line}: {e.Message}", e);
        }

        var catalog = new TrailCatalog(
            file.Version ?? throw new InvalidOperationException($"{source}: falta 'version'."),
            [.. file.Trails.Select(t => new Trail(t.Id ?? "", t.Name ?? "", t.Description ?? "", t.Weights))]);

        var errors = TrailCatalogRules.Validate(catalog, dimensionIds);
        if (errors.Count > 0)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"{source} tem {errors.Count} erro(s):{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", errors)}"));

        return catalog;
    }

    // Propriedade desconhecida é erro: um erro de digitação no YAML não pode passar em silêncio.
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

#pragma warning disable CA1812, CA2227, CA1002 // instanciados por reflexão; listas mutáveis exigidas pelo desserializador
    private sealed class CatalogFile
    {
        public string? Version { get; set; }
        public List<TrailFile> Trails { get; set; } = [];
    }

    private sealed class TrailFile
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public Dictionary<string, decimal> Weights { get; set; } = [];
    }
#pragma warning restore CA1812, CA2227, CA1002
}
