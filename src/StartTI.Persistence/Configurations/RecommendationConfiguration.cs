using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;
using StartTI.Domain.Users;

namespace StartTI.Persistence.Configurations;

/// <summary>As trilhas recomendadas ficam em jsonb, com nome, descrição e o porquê como eram no cálculo.</summary>
internal sealed class RecommendationConfiguration : IEntityTypeConfiguration<Recommendation>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Recommendation> builder)
    {
        builder.ToTable("recommendations");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.CatalogVersion).HasMaxLength(40).IsRequired();

        builder.Property(r => r.Trails)
            .HasColumnName("items")
            .HasColumnType("jsonb")
            .HasConversion(
                t => JsonSerializer.Serialize(t, Json),
                v => JsonSerializer.Deserialize<List<RecommendedTrail>>(v, Json) ?? new List<RecommendedTrail>(),
                new ValueComparer<IReadOnlyList<RecommendedTrail>>((a, b) => ReferenceEquals(a, b), v => v.GetHashCode(), v => v))
            .IsRequired();

        // Uma recomendação por diagnóstico: o Worker pode receber o mesmo evento duas vezes.
        builder.HasIndex(r => r.DiagnosticId).IsUnique();
        builder.HasIndex(r => new { r.UserId, r.CreatedAt });

        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DiagnosticAttempt>().WithMany().HasForeignKey(r => r.DiagnosticId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TrailChoiceConfiguration : IEntityTypeConfiguration<TrailChoice>
{
    public void Configure(EntityTypeBuilder<TrailChoice> builder)
    {
        builder.ToTable("trail_choices");
        builder.HasKey(c => c.UserId);
        builder.Property(c => c.UserId).ValueGeneratedNever();
        builder.Property(c => c.TrailId).HasMaxLength(50).IsRequired();

        builder.HasOne<User>().WithOne().HasForeignKey<TrailChoice>(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Recommendation>().WithMany().HasForeignKey(c => c.RecommendationId).OnDelete(DeleteBehavior.Cascade);
    }
}
