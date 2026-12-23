using StartTI.Domain.Recommendations;

namespace StartTI.Application.Recommendations;

/// <summary>Catálogos de trilhas curados (ADR 0010). Os antigos continuam acessíveis pela versão.</summary>
public interface ITrailCatalog
{
    TrailCatalog Current { get; }

    TrailCatalog? Find(string version);
}

public sealed class RecommendationOptions
{
    public const string SectionName = "Recommendation";

    /// <summary>Versão do catálogo usada nas recomendações novas.</summary>
    public string CurrentCatalogVersion { get; set; } = "";

    /// <summary>Pasta dos arquivos YAML, relativa à pasta da aplicação.</summary>
    public string ContentPath { get; set; } = "content/trilhas";
}
