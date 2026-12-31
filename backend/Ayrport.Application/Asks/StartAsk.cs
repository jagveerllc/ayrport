using System.Globalization;
using Ayrport.Application.Access;
using Ayrport.Application.Ai;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Ai;
using MediatR;

namespace Ayrport.Application.Asks;

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/draft/asks</c>: begins to work on what somebody asks for, and answers at once.
/// <paramref name="Revision"/> and <paramref name="ReleaseRevision"/> are of the draft that they see. The result waits in the ask until
/// their page takes it over.
/// </summary>
public sealed record StartAskCommand(string? Subject, string WorkspaceId, Guid WorkId, AskKind Kind, string Brief, Guid Revision,
    string ReleaseRevision, string? Model, AskPoint? Point, AskOpenFile? Open) : IRequest<DraftResult<Ask>>;

public sealed class StartAskCommandValidator : AbstractValidator<StartAskCommand>
{
    public const int MaxBrief = 4000;

    public StartAskCommandValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        // The plan says what a first version will be.
        RuleFor(x => x.Brief).Must((ask, brief) => brief is not null && brief.Length <= MaxBrief && !brief.Contains('\0') &&
                (ask.Kind == AskKind.Make || !string.IsNullOrWhiteSpace(brief)))
            .WithMessage($"Say what you want, in up to {MaxBrief} characters.")
            .Must(brief => brief is null || !ProviderInputs.Sensitive(brief)).WithMessage("Leave keys and passwords out.");
        RuleFor(x => x.Point).Must(point => point is null || point is { Screen: "wide" or "phone", X: >= 0 and <= 100, Y: >= 0 and <= 100 })
            .WithMessage("Point at a place on the screen “wide” or “phone”, in percent.");
        RuleFor(x => x.Open).Must(open => open is null || open is { Path.Length: > 0 and <= PackagePath.MaxLength } &&
                PackagePath.Refusal(open.Path) is null && open.From.HasValue == open.To.HasValue && open.From is null or >= 1 && !(open.To < open.From))
            .WithMessage("Name the open file, and the first and last line that are selected in it.");
    }
}

public sealed class StartAskCommandHandler(DraftAccess access, IDraftStore drafts, IAskStore asks, IAskQueue queue, AiModels models,
    IWorkspacePlans plans, FoundingCatalogOptions founding, TimeProvider clock) : IRequestHandler<StartAskCommand, DraftResult<Ask>>
{
    /// <summary>For one person, in all their titles.</summary>
    public const int AtOnce = 3;

    public async Task<DraftResult<Ask>> Handle(StartAskCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not { } title ||
            !models.Enabled || !founding.Allows(request.Subject, request.WorkspaceId) || !AskRules.Helps(title)) return DraftOutcome.NotFound;
        var model = models.Choose(request.Model);
        // The run checks it again. Here the page can say it at once, with the way to another plan.
        if (await plans.GetAsync(request.Subject!, request.WorkspaceId, cancellationToken) is not { } plan) return DraftOutcome.NotFound;
        plan.RequireFeature("ai", "This workspace's plan doesn't include AI.");

        var snapshot = await drafts.FindAsync(request.WorkId, cancellationToken);
        if (snapshot?.Draft is not { } draft || draft.Revision != request.Revision || draft.ReleaseRevision != request.ReleaseRevision ||
            snapshot.ReleaseRevision.ToString(CultureInfo.InvariantCulture) != request.ReleaseRevision) return DraftOutcome.Conflict;
        if (!WorkProject.Valid(draft.Content)) return DraftOutcome.Invalid;

        var earlier = await asks.ListAsync(request.WorkId, cancellationToken);
        var now = clock.GetUtcNow();
        var ask = new NewAsk(Guid.NewGuid(), request.WorkId, request.Subject!, request.Kind, request.Brief.Trim(), model.Id, now, now + AskRun.StepTime);
        // So that nobody keeps the workers that play the results for themselves.
        var start = await asks.StartAsync(ask, AtOnce, cancellationToken);
        if (start != AskStart.Begun)
            throw new AskRunningException(start == AskStart.PersonBusy
                ? "The AI model is working on other titles of yours. Wait until one of them is done."
                : "The AI model is still working on the last request for this title. Wait for it, or stop it.");
        queue.Add(new(ask.Id, ask.Subject, request.WorkspaceId, request.WorkId, ask.Kind, ask.Brief, model, draft.Content, request.Point, request.Open, earlier));
        return new(DraftOutcome.Ok, new Ask(ask.Id, ask.Kind, AskState.Working, AskStep.Writing, ask.Brief, ask.Model, null, null, null, [], null, 0, null, now, null));
    }
}

/// <summary>409 <c>ask-running</c>: the model works on one thing at a time for a title, and on a few for a person.</summary>
public sealed class AskRunningException(string message) : ProblemException("ask-running", 409, "Still working", message);

public static class AskRules
{
    /// <summary>Whoever moderates decides about these first, and the text of a copy is also its first maker's.</summary>
    public static bool Helps(IEditableWork title) => title.RemixCredit is null && !title.IsHidden && !title.Content.IsMature;
}
