using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StartTI.Api.Http;
using StartTI.Application.Messaging;
using StartTI.Application.Recommendations;

namespace StartTI.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/recommendation")]
public sealed class RecommendationController(ISender sender) : ControllerBase
{
    /// <summary>
    /// Trilhas do último diagnóstico concluído (US-23). <c>pending</c> enquanto o Worker calcula, com a anterior em
    /// <c>previous</c>; <c>404</c> sem diagnóstico concluído.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<RecommendationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecommendationResponse>> Get(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetRecommendation(User.Id()), cancellationToken);
        return result.IsSuccess ? RecommendationResponse.From(result.Value) : this.ToProblem(result.Error);
    }

    /// <summary>Escolhe ou troca a trilha atual entre as recomendadas (US-24).</summary>
    [HttpPut("choice")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Choose(ChooseTrailRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ChooseTrail(User.Id(), request.TrailId ?? ""), cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error);
    }
}

public sealed record ChooseTrailRequest(string? TrailId);

public sealed record ReasonResponse(string DimensionId, string Name, int Score);

public sealed record TrailResponse(string Id, string Name, string Description, int Affinity, IReadOnlyList<ReasonResponse> Reasons);

public sealed record RecommendedTrailsResponse(Guid DiagnosticId, DateTimeOffset CreatedAt, bool Balanced, IReadOnlyList<TrailResponse> Trails)
{
    internal static RecommendedTrailsResponse? From(RecommendationView? view) => view is null ? null : new(
        view.DiagnosticId, view.CreatedAt, view.Balanced,
        [.. view.Trails.Select(t => new TrailResponse(t.TrailId, t.Name, t.Description, t.Affinity,
            [.. t.Reasons.Select(r => new ReasonResponse(r.DimensionId, r.Name, r.Score))]))]);
}

/// <summary>
/// <c>status</c> é <c>ready</c> (campos da recomendação preenchidos) ou <c>pending</c> (só <c>previous</c>, que pode ser
/// nulo). <c>chosenTrailId</c> e <c>chosenTrailName</c> são a trilha atual nos dois casos.
/// </summary>
public sealed record RecommendationResponse(
    string Status,
    Guid? DiagnosticId,
    DateTimeOffset? CreatedAt,
    bool? Balanced,
    IReadOnlyList<TrailResponse>? Trails,
    RecommendedTrailsResponse? Previous,
    string? ChosenTrailId,
    bool ChosenTrailOutdated,
    string? ChosenTrailName)
{
    public const string Ready = "ready";
    public const string Pending = "pending";

    public static RecommendationResponse From(RecommendationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var current = RecommendedTrailsResponse.From(state.Current);
        return new RecommendationResponse(
            state.Ready ? Ready : Pending,
            current?.DiagnosticId, current?.CreatedAt, current?.Balanced, current?.Trails,
            RecommendedTrailsResponse.From(state.Previous),
            state.ChosenTrailId, state.ChosenTrailOutdated, state.ChosenTrailName);
    }
}
