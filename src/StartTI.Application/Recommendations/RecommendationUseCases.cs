using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using StartTI.Application.Abstractions;
using StartTI.Application.Diagnostics;
using StartTI.Application.Messaging;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Diagnostics;
using StartTI.Domain.Recommendations;

namespace StartTI.Application.Recommendations;

/// <summary>Uma recomendação pronta, como o front precisa.</summary>
public sealed record RecommendationView(Guid Id, Guid DiagnosticId, DateTimeOffset CreatedAt, bool Balanced, IReadOnlyList<RecommendedTrail> Trails)
{
    internal static RecommendationView From(Recommendation r) => new(r.Id, r.DiagnosticId, r.CreatedAt, r.Balanced, r.Trails);
}

/// <summary>
/// Situação da recomendação do último diagnóstico concluído. <see cref="Current"/> nulo quer dizer que o Worker ainda
/// está calculando; aí <see cref="Previous"/> é a recomendação anterior, se houver.
/// </summary>
public sealed record RecommendationState(
    RecommendationView? Current,
    RecommendationView? Previous,
    string? ChosenTrailId,
    bool ChosenTrailOutdated,
    string? ChosenTrailName = null)
{
    public bool Ready => Current is not null;
}

/// <summary>
/// Calcula e grava as trilhas de um diagnóstico concluído (US-23). Roda no Worker, a partir do evento
/// <c>diagnostico.concluido.v1</c>. Se a recomendação desse diagnóstico já existe, não faz nada.
/// </summary>
public sealed record RecommendTrails(Guid DiagnosticId, Guid UserId) : IRequest<Result>;

internal sealed class RecommendTrailsHandler(
    IDiagnosticRepository diagnostics,
    IRecommendationRepository recommendations,
    IQuestionnaireCatalog questionnaires,
    ITrailCatalog trails,
    IUnitOfWork unitOfWork) : IRequestHandler<RecommendTrails, Result>
{
    public async Task<Result> Handle(RecommendTrails request, CancellationToken cancellationToken)
    {
        if (await recommendations.GetByDiagnosticAsync(request.DiagnosticId, cancellationToken).ConfigureAwait(false) is not null)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // grava a inbox de quem chamou
            return Result.Success();
        }

        var attempt = await diagnostics.GetAsync(request.DiagnosticId, request.UserId, cancellationToken).ConfigureAwait(false);
        if (attempt is not { Status: DiagnosticStatus.Completed, Profile: { } profile })
            return DiagnosticErrors.NotFound;

        var questionnaire = SaveDiagnosticAnswersHandler.QuestionnaireOf(questionnaires, attempt);
        var catalog = trails.Current;
        var result = TrailRecommender.Recommend(catalog, questionnaire.Dimensions, profile);
        recommendations.Add(Recommendation.Create(attempt.UserId, attempt.Id, catalog, result));

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>Recomendação do último diagnóstico concluído, ou o aviso de que ela está sendo calculada (US-23).</summary>
public sealed record GetRecommendation(Guid UserId) : IRequest<Result<RecommendationState>>;

internal sealed class GetRecommendationHandler(
    IDiagnosticRepository diagnostics,
    IRecommendationRepository recommendations,
    ITrailCatalog trailCatalog)
    : IRequestHandler<GetRecommendation, Result<RecommendationState>>
{
    public async Task<Result<RecommendationState>> Handle(GetRecommendation request, CancellationToken cancellationToken)
    {
        var latest = await diagnostics.GetLatestCompletedAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (latest is null)
            return DiagnosticErrors.NotFound;

        var current = await recommendations.GetByDiagnosticAsync(latest.Id, cancellationToken).ConfigureAwait(false);
        var previous = current is null
            ? await recommendations.GetLatestAsync(request.UserId, cancellationToken).ConfigureAwait(false)
            : null;
        var choice = await recommendations.GetChoiceAsync(request.UserId, cancellationToken).ConfigureAwait(false);

        // A trilha atual está fora da recomendação nova: o app avisa e oferece trocar (US-24).
        var outdated = choice is not null && current is not null && !current.Contains(choice.TrailId);
        return new RecommendationState(
            current is null ? null : RecommendationView.From(current),
            previous is null ? null : RecommendationView.From(previous),
            choice?.TrailId,
            outdated,
            // O nome vem do catálogo, para o app mostrar a trilha atual mesmo fora da recomendação nova.
            choice is null ? null : trailCatalog.Current.Find(choice.TrailId)?.Name);
    }
}

/// <summary>Escolhe ou troca a trilha atual entre as da recomendação pronta mais recente (US-24).</summary>
public sealed record ChooseTrail(Guid UserId, string TrailId) : IRequest<Result>;

internal sealed class ChooseTrailValidator : AbstractValidator<ChooseTrail>
{
    public ChooseTrailValidator() =>
        RuleFor(x => x.TrailId).NotEmpty().WithMessage(RecommendationErrors.TrailNotRecommended).MaximumLength(50);
}

internal sealed class ChooseTrailHandler(
    IRecommendationRepository recommendations,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : IRequestHandler<ChooseTrail, Result>
{
    public async Task<Result> Handle(ChooseTrail request, CancellationToken cancellationToken)
    {
        var recommendation = await recommendations.GetLatestAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (recommendation is null)
            return RecommendationErrors.NotReady;

        var choice = await recommendations.GetChoiceAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var isNew = choice is null;
        choice ??= TrailChoice.For(request.UserId);

        var previousTrail = isNew ? null : choice.TrailId;
        var chosen = choice.Choose(recommendation, request.TrailId, timeProvider.GetUtcNow());
        if (!chosen.IsSuccess)
            return chosen;

        if (isNew)
            recommendations.Add(choice);
        if (previousTrail != request.TrailId)
            auditLog.Record(AuditEventType.TrailChosen, request.UserId, new Dictionary<string, string>
            {
                ["trailId"] = request.TrailId,
                ["previousTrailId"] = previousTrail ?? "",
                ["catalogVersion"] = recommendation.CatalogVersion,
            });

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

public static class RecommendationRegistration
{
    /// <summary>
    /// Só o caso de uso que o Worker roda, sem o resto da Application (que precisa de JWT, termos etc.). Chamado direto
    /// pelo consumidor, que grava a inbox no mesmo SaveChanges.
    /// </summary>
    public static IServiceCollection AddRecommendationWorker(this IServiceCollection services)
    {
        services.AddScoped<IRequestHandler<RecommendTrails, Result>, RecommendTrailsHandler>();
        return services;
    }
}
