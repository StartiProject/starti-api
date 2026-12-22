using FluentValidation;
using StartTI.Application.Abstractions;
using StartTI.Application.Events;
using StartTI.Application.Messaging;
using StartTI.Domain.Auditing;
using StartTI.Domain.Common;
using StartTI.Domain.Diagnostics;

namespace StartTI.Application.Diagnostics;

/// <summary>Diagnóstico em andamento como o front precisa: respostas e a versão para a próxima gravação.</summary>
public sealed record DiagnosticView(
    Guid Id,
    string QuestionnaireVersion,
    IReadOnlyDictionary<string, DiagnosticAnswer> Answers,
    uint Version,
    DateTimeOffset StartedAt)
{
    public static DiagnosticView From(DiagnosticAttempt attempt) =>
        new(attempt.Id, attempt.QuestionnaireVersion, attempt.Answers, attempt.Version, attempt.StartedAt);
}

public sealed record DimensionScore(string Id, string Name, string Description, int Score);

/// <summary>Perfil pronto para exibir: dimensões na ordem do questionário e as duas mais fortes em destaque.</summary>
public sealed record ProfileView(
    Guid DiagnosticId,
    string QuestionnaireVersion,
    DateTimeOffset CompletedAt,
    IReadOnlyList<DimensionScore> Scores,
    IReadOnlyList<string> Strongest,
    IReadOnlyList<ProfileContextItem> Context)
{
    public const int StrongestCount = 2;

    internal static ProfileView From(DiagnosticAttempt attempt, Questionnaire questionnaire)
    {
        var profile = attempt.Profile ?? throw new InvalidOperationException("Diagnóstico sem perfil.");
        var scores = questionnaire.Dimensions
            .Select(d => new DimensionScore(d.Id, d.Name, d.Description, profile.Scores.GetValueOrDefault(d.Id)))
            .ToList();
        var strongest = scores.OrderByDescending(s => s.Score).Take(StrongestCount).Select(s => s.Id).ToList();
        return new ProfileView(attempt.Id, attempt.QuestionnaireVersion, attempt.CompletedAt!.Value, scores, strongest, profile.Context);
    }
}

public sealed record GetQuestionnaire : IRequest<Result<Questionnaire>>;

internal sealed class GetQuestionnaireHandler(IQuestionnaireCatalog catalog) : IRequestHandler<GetQuestionnaire, Result<Questionnaire>>
{
    public Task<Result<Questionnaire>> Handle(GetQuestionnaire request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<Questionnaire>>(catalog.Current);
}

/// <summary>Começa um diagnóstico ou devolve o que já está em andamento (US-07, US-09, US-11).</summary>
public sealed record StartDiagnostic(Guid UserId) : IRequest<Result<StartedDiagnostic>>;

public sealed record StartedDiagnostic(DiagnosticView Diagnostic, bool Created);

internal sealed class StartDiagnosticHandler(
    IDiagnosticRepository diagnostics,
    IQuestionnaireCatalog catalog,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : IRequestHandler<StartDiagnostic, Result<StartedDiagnostic>>
{
    public async Task<Result<StartedDiagnostic>> Handle(StartDiagnostic request, CancellationToken cancellationToken)
    {
        var current = await diagnostics.GetInProgressAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (current is not null)
            return new StartedDiagnostic(DiagnosticView.From(current), Created: false);

        var attempt = DiagnosticAttempt.Start(request.UserId, catalog.Current, timeProvider.GetUtcNow());
        diagnostics.Add(attempt);
        auditLog.Record(AuditEventType.DiagnosticStarted, request.UserId,
            new Dictionary<string, string> { ["questionnaireVersion"] = attempt.QuestionnaireVersion });
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new StartedDiagnostic(DiagnosticView.From(attempt), Created: true);
    }
}

public sealed record GetCurrentDiagnostic(Guid UserId) : IRequest<Result<DiagnosticView>>;

internal sealed class GetCurrentDiagnosticHandler(IDiagnosticRepository diagnostics)
    : IRequestHandler<GetCurrentDiagnostic, Result<DiagnosticView>>
{
    public async Task<Result<DiagnosticView>> Handle(GetCurrentDiagnostic request, CancellationToken cancellationToken)
    {
        var current = await diagnostics.GetInProgressAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        return current is null ? DiagnosticErrors.NotFound : DiagnosticView.From(current);
    }
}

/// <summary>Salva as respostas de um bloco. <see cref="Version"/> é a que o cliente carregou (US-09).</summary>
public sealed record SaveDiagnosticAnswers(Guid UserId, Guid DiagnosticId, uint Version, IReadOnlyDictionary<string, DiagnosticAnswer> Answers)
    : IRequest<Result<DiagnosticView>>
{
    public override string ToString() => nameof(SaveDiagnosticAnswers); // respostas não vão para o log
}

internal sealed class SaveDiagnosticAnswersValidator : AbstractValidator<SaveDiagnosticAnswers>
{
    public const int MaxAnswersPerSave = 100;

    public SaveDiagnosticAnswersValidator()
    {
        RuleFor(x => x.Answers).NotEmpty().WithMessage("Envie pelo menos uma resposta.")
            .Must(a => a.Count <= MaxAnswersPerSave).WithMessage($"Envie no máximo {MaxAnswersPerSave} respostas.");
    }
}

internal sealed class SaveDiagnosticAnswersHandler(
    IDiagnosticRepository diagnostics,
    IQuestionnaireCatalog catalog,
    IUnitOfWork unitOfWork) : IRequestHandler<SaveDiagnosticAnswers, Result<DiagnosticView>>
{
    public async Task<Result<DiagnosticView>> Handle(SaveDiagnosticAnswers request, CancellationToken cancellationToken)
    {
        var attempt = await diagnostics.GetAsync(request.DiagnosticId, request.UserId, cancellationToken).ConfigureAwait(false);
        if (attempt is null)
            return DiagnosticErrors.NotFound;
        if (attempt.Version != request.Version)
            return DiagnosticErrors.ChangedElsewhere;

        var saved = attempt.SaveAnswers(QuestionnaireOf(catalog, attempt), request.Answers);
        if (!saved.IsSuccess)
            return saved.Error;

        return await DiagnosticSave.Commit(unitOfWork, cancellationToken).ConfigureAwait(false)
            ?? (Result<DiagnosticView>)DiagnosticView.From(attempt);
    }

    internal static Questionnaire QuestionnaireOf(IQuestionnaireCatalog catalog, DiagnosticAttempt attempt) =>
        catalog.Find(attempt.QuestionnaireVersion)
        ?? throw new InvalidOperationException($"Questionário '{attempt.QuestionnaireVersion}' não está mais publicado.");
}

/// <summary>Conclui e devolve o perfil (US-10, US-14).</summary>
public sealed record CompleteDiagnostic(Guid UserId, Guid DiagnosticId, uint Version) : IRequest<Result<ProfileView>>;

internal sealed class CompleteDiagnosticHandler(
    IDiagnosticRepository diagnostics,
    IQuestionnaireCatalog catalog,
    IAuditLog auditLog,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : IRequestHandler<CompleteDiagnostic, Result<ProfileView>>
{
    public async Task<Result<ProfileView>> Handle(CompleteDiagnostic request, CancellationToken cancellationToken)
    {
        var attempt = await diagnostics.GetAsync(request.DiagnosticId, request.UserId, cancellationToken).ConfigureAwait(false);
        if (attempt is null)
            return DiagnosticErrors.NotFound;
        if (attempt.Version != request.Version)
            return DiagnosticErrors.ChangedElsewhere;

        var questionnaire = SaveDiagnosticAnswersHandler.QuestionnaireOf(catalog, attempt);
        var completed = attempt.Complete(questionnaire, timeProvider.GetUtcNow());
        if (!completed.IsSuccess)
            return completed.Error;

        auditLog.Record(AuditEventType.DiagnosticCompleted, request.UserId,
            new Dictionary<string, string> { ["questionnaireVersion"] = attempt.QuestionnaireVersion });
        // Na mesma transação da conclusão (R-06.1): ou os dois ficam gravados, ou nenhum.
        outbox.Add(new DiagnosticoConcluido(attempt.Id, request.UserId, attempt.QuestionnaireVersion));

        return await DiagnosticSave.Commit(unitOfWork, cancellationToken).ConfigureAwait(false)
            ?? (Result<ProfileView>)ProfileView.From(attempt, questionnaire);
    }
}

public sealed record GetProfile(Guid UserId) : IRequest<Result<ProfileView>>;

internal sealed class GetProfileHandler(IDiagnosticRepository diagnostics, IQuestionnaireCatalog catalog)
    : IRequestHandler<GetProfile, Result<ProfileView>>
{
    public async Task<Result<ProfileView>> Handle(GetProfile request, CancellationToken cancellationToken)
    {
        var latest = await diagnostics.GetLatestCompletedAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        return latest is null
            ? DiagnosticErrors.NotFound
            : ProfileView.From(latest, SaveDiagnosticAnswersHandler.QuestionnaireOf(catalog, latest));
    }
}

internal static class DiagnosticSave
{
    /// <summary>Grava; se outra aba gravou no meio do caminho, devolve o erro de conflito em vez de lançar.</summary>
    public static async Task<Error?> Commit(IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ConcurrencyConflictException)
        {
            return DiagnosticErrors.ChangedElsewhere;
        }
    }
}
