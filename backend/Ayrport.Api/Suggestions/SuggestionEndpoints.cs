using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Suggestions;

internal sealed class SuggestionOptions
{
    public bool Enabled { get; init; }
    public string? Disclosure { get; init; }
    public string[] Workspaces { get; init; } = [];
    public string[] Actions { get; init; } = [];
    public ProviderLimit Installation { get; init; } = new();
    public ProviderLimit Workspace { get; init; } = new();
    public ProviderLimit Person { get; init; } = new();
}

internal sealed record Capability(bool Enabled, string? Provider, string? Disclosure, string[] Actions, string? Notice)
{
    public static readonly Capability Off = new(false, null, null, [], null);
}

internal sealed class SuggestionEndpoints(DraftAccess access, IDraftStore drafts, FoundingCatalogOptions founding,
    SuggestionOptions options, StudioMediaOptions media, IOptions<AiOptions> settings, IAiClient model, ProviderAdmission budget,
    AyrportDbContext db, ILogger<SuggestionEndpoints> logger)
{
    public static void Register(IServiceCollection services, IConfiguration config)
    {
        var options = config.GetSection("Suggestions").Get<SuggestionOptions>() ?? new();
        services.AddSingleton(options);
        // Turning assistance off must also allow an operator to remove all model credentials.
        services.AddAi(options.Enabled ? config : new ConfigurationBuilder().Build());
        services.AddScoped<ProviderAdmission>();
        services.AddScoped<SuggestionEndpoints>();
    }

    public static void Map(RouteGroupBuilder draft)
    {
        draft.MapGet("/suggestions", async (string workspaceId, Guid gameId, HttpContext http,
            SuggestionEndpoints handler, CancellationToken ct) =>
            await handler.CheckAsync(http, workspaceId, gameId, null, ct) is { } capability
                ? Results.Ok(capability) : ApiProblems.NotFound()).LimitEdits();
        draft.MapPost("/suggestions", (string workspaceId, Guid gameId, HttpContext http, SuggestionRequest request,
            SuggestionEndpoints handler, CancellationToken ct) => handler.SendAsync(http, workspaceId, gameId, request, ct))
            .WithMetadata(new RequestSizeLimitAttribute(16 * 1024)).Limit("draft-suggestions", 8);
    }

    private async Task<Capability?> CheckAsync(HttpContext http, string workspace, Guid gameId, string? kind, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.AgentId() != null || http.User.Subject() is not { } actor ||
            await access.OpenAsync(workspace, gameId, actor, ct) is not { } game ||
            kind != null && game.Kind != kind) return null;
        var ai = settings.Value;
        if (!options.Enabled || !ai.Enabled || !Enum.IsDefined(ai.Provider) || string.IsNullOrWhiteSpace(ai.Model) ||
            string.IsNullOrWhiteSpace(options.Disclosure) || !options.Workspaces.Contains(workspace) ||
            !options.Installation.Allows(SuggestionTask.Maximum) || !options.Workspace.Allows(SuggestionTask.Maximum) ||
            !options.Person.Allows(SuggestionTask.Maximum) || game.RemixCredit is not null || game.IsHidden || game.Rating.Suitability != "general" ||
            !founding.Allows(actor, workspace) || !WebSettings.Read(http.RequestServices).Catalog.Publishable.Contains(game.Kind) ||
            await db.Set<Profile>().AnyAsync(p => p.Id == workspace && p.Hidden, ct)) return Capability.Off;
        var allowed = SuggestionTask.Allowed(game.Kind).Intersect(options.Actions)
            .Where(action => action is not ("layout" or "notes") || media.Enabled).ToArray();
        // An older tab (or replica) must never silently approve a different recipient.
        var notice = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            ai.Provider, ai.Model, ai.ProjectId, ai.Location, ai.BaseUrl, options.Disclosure
        })));
        return allowed.Length == 0 ? Capability.Off : new(true, ai.Provider.ToString(), options.Disclosure, allowed, notice);
    }

    private static IResult Conflict() => ApiProblems.Problem(409, "draft-conflict",
        "The draft or its versions changed. Compare them before asking again.");

    private static IResult Unavailable() => ApiProblems.Problem(503, "suggestions-unavailable",
        "Suggestions are unavailable. You can keep editing.");

    private static IResult Declined() => ApiProblems.Problem(422, "suggestion-declined",
        "No usable suggestion was returned. Try a different general-audience brief or continue editing.");

    private async Task<IResult> SendAsync(HttpContext http, string workspace, Guid gameId, SuggestionRequest request,
        CancellationToken ct)
    {
        if (request.Kind is null || await CheckAsync(http, workspace, gameId, request.Kind, ct) is not { } capability ||
            !capability.Actions.Contains(request.Action)) return ApiProblems.NotFound();
        if (request.Notice != capability.Notice)
            return ApiProblems.Problem(409, "suggestion-notice", "Reload to review the current provider and disclosure.");
        if (!long.TryParse(request.ReleaseRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            return ApiProblems.Invalid("Send the current release counter.");
        var snapshot = await drafts.FindAsync(gameId, ct);
        if (snapshot == null || snapshot.ReleaseRevision != revision || snapshot.Draft?.Revision != request.Revision ||
            snapshot.Draft is { } draft && (draft.ReleaseId != request.ReleaseId ||
                draft.ReleaseRevision != request.ReleaseRevision) ||
            request.ReleaseId is Guid release && !await drafts.HasVersionAsync(gameId, release, ct)) return Conflict();
        if (SuggestionTask.Create(request, snapshot.Draft?.Content ?? default) is not { } task)
            return ApiProblems.Invalid("Check the brief, general-audience wording, selection and target.");

        try
        {
            var result = await budget.ReserveAsync(http.User.Subject()!, workspace, request.Action, request.RequestId,
                SuggestionTask.Maximum, options.Installation, options.Workspace, options.Person, ct);
            if (result.RetryAfter is { } delay)
            {
                http.Response.Headers.RetryAfter = delay.ToString(CultureInfo.InvariantCulture);
                return ApiProblems.Problem(429, "suggestion-limit", "Suggestions are at capacity. Try later.");
            }
            if (result.Receipt == null)
                return ApiProblems.Problem(409, "suggestion-duplicate", "This request was already attempted.");
            return await DispatchAsync(http, workspace, gameId, revision, result.Receipt, task, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Never log the provider's error. It can echo private content, credentials or the endpoint.
            logger.LogError("Suggestion dispatch or accounting failed");
            return Unavailable();
        }
    }

    private async Task<IResult> DispatchAsync(HttpContext http, string workspace, Guid gameId, long revision,
        string receipt, SuggestionTask task, CancellationToken ct)
    {
        var request = task.Input;
        async Task<bool> CurrentAsync(CancellationToken token) =>
            await CheckAsync(http, workspace, gameId, request.Kind, token) is { } allowed &&
            allowed.Notice == request.Notice && allowed.Actions.Contains(request.Action) &&
            (await drafts.StateAsync(gameId, token)).Matches(request.Revision, revision);

        static long? Known(AiUsage? usage) => usage is { Input: > 0, Output: > 0 } &&
            usage.Input <= long.MaxValue - usage.Output ? usage.Input + usage.Output : null;

        long? used = 0;
        try
        {
            // A withdrawal or edit while waiting for admission must prevent disclosure.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(35));
            if (!await CurrentAsync(limit.Token)) return Conflict();
            limit.Token.ThrowIfCancellationRequested();
            used = null;
            var answer = await model.AskAsync(task.Question, limit.Token);
            used = Known(answer.Usage);
            if (task.Validate(answer.Json) is not { } proposal) return Declined();
            if (!await CurrentAsync(limit.Token)) return Conflict();
            return Results.Ok(proposal);
        }
        catch (AiAnswerException error)
        {
            used = Known(error.Usage);
            return Declined();
        }
        catch (AiRefusedException)
        {
            used = 0;
            return Unavailable();
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return ApiProblems.Problem(504, "suggestion-timeout", "The suggestion took too long. It won't be retried.");
        }
        finally
        {
            // Settle independently of a closed browser. Failure leaves the full reservation in place.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            // An unknown outcome can still be running upstream. Let its lease expire naturally.
            if (used.HasValue) await budget.SettleAsync(receipt, used, cleanup.Token);
        }
    }
}
