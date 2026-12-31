using System.Globalization;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Suggestions;

/// <summary>A single bounded proposal against an immutable selection. Never persists source,
/// model responses or prompts. Applying reviewed edits uses the ordinary optimistic draft save.</summary>
internal sealed class SuggestionEndpoints(DraftAccess access, IDraftStore drafts, SuggestionOptions options,
    IDeletedAccounts deleted, IWorkspaceEntitlements entitlements,
    ProviderBudget limits, ProviderAdmission admission, IAssistantGateway gateway, TimeProvider clock,
    AyrportDbContext db, ILogger<SuggestionEndpoints> logger)
{
    public static void Register(IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<SuggestionOptions>().Bind(config.GetSection("Suggestions")).ValidateOnStart();
        services.AddSingleton<IValidateOptions<SuggestionOptions>, SuggestionOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<SuggestionOptions>>().Value);
        services.AddSingleton(config.GetSection("ProviderBudget").Get<ProviderBudget>() ?? new());
        services.AddScoped<ProviderAdmission>();
        services.AddScoped<SuggestionEndpoints>();
        services.AddHttpClient<IAssistantGateway, AssistantGateway>().RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
            });
    }

    public static void Map(RouteGroupBuilder draft)
    {
        draft.MapGet("/assistant", async (string workspaceId, Guid gameId, HttpContext http,
            SuggestionEndpoints handler, CancellationToken ct) =>
            await handler.CheckAsync(http, workspaceId, gameId, ct) is { } capability
                ? Results.Ok(capability) : ApiProblems.NotFound()).LimitEdits();
        draft.MapPost("/assistant", (string workspaceId, Guid gameId, HttpContext http, SuggestionRequest request,
            SuggestionEndpoints handler, CancellationToken ct) => handler.SendAsync(http, workspaceId, gameId, request, ct))
            .WithMetadata(new RequestSizeLimitAttribute(24 * 1024)).Limit("draft-suggestions", 8);
    }

    private async Task<Capability?> CheckAsync(HttpContext http, string workspace, Guid gameId, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.AgentId() != null || http.User.IsKey() || http.User.Subject() is not { } actor ||
            await deleted.ContainsAsync(actor, ct) || await access.OpenAsync(workspace, gameId, actor, ct) is not { } game) return null;
        if (game.RemixCredit is not null || game.IsHidden || game.Rating.Suitability != "general" ||
            !ArtifactTests.Allowed(http.RequestServices, workspace, actor) ||
            await entitlements.GetAsync(workspace, ct) is not { } grant || !grant.IsActiveAt(clock.GetUtcNow()) ||
            await db.Set<Profile>().AnyAsync(p => p.Id == workspace && p.Hidden, ct)) return Capability.Off;
        return options.For(workspace, limits);
    }

    private static IResult Conflict() => ApiProblems.Problem(409, "draft-conflict",
        "The draft or its versions changed. Compare them before asking again.");

    private async Task<IResult> SendAsync(HttpContext http, string workspace, Guid gameId, SuggestionRequest request,
        CancellationToken ct)
    {
        if (await CheckAsync(http, workspace, gameId, ct) is not { Enabled: true } capability)
            return ApiProblems.NotFound();
        if (request.Notice != capability.Notice)
            return ApiProblems.Problem(409, "suggestion-notice", "Review the current provider and disclosure.");
        if (!long.TryParse(request.ReleaseRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            return ApiProblems.Invalid("Send the current release counter.");
        var snapshot = await drafts.FindAsync(gameId, ct);
        if (snapshot?.Draft is not { } draft || snapshot.ReleaseRevision != revision ||
            draft.Revision != request.Revision || draft.ReleaseRevision != request.ReleaseRevision) return Conflict();
        if (AssistantContract.Select(draft.Content, request) is not { } selection)
            return ApiProblems.Invalid("Check the brief and the selected text. Keep credentials and generated files private.");

        try
        {
            var result = await admission.ReserveAsync(http.User.Subject()!, workspace, "assistant", request.RequestId,
                AssistantContract.MaximumTokens, options.Installation, options.Workspace, options.Person, ct, options.MaxCostMicros);
            if (result.RetryAfter is { } delay)
            {
                http.Response.Headers.RetryAfter = delay.ToString(CultureInfo.InvariantCulture);
                return ApiProblems.Problem(429, "suggestion-limit", "The assistant is at capacity. Try later.");
            }
            if (result.Receipt == null)
                return ApiProblems.Problem(409, "suggestion-duplicate", "This request was already attempted.");
            return await DispatchAsync(http, workspace, gameId, revision, result.Receipt, result.Deadline!.Value, request, selection, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Exceptions may include a transport address, a provider answer or content.
            logger.LogError("Assistant dispatch or accounting failed");
            return ApiProblems.Problem(503, "suggestions-unavailable", "The assistant is unavailable. You can keep editing.");
        }
    }

    private async Task<IResult> DispatchAsync(HttpContext http, string workspace, Guid gameId, long revision,
        string receipt, DateTimeOffset deadline, SuggestionRequest request, SelectedText[] selection, CancellationToken ct)
    {
        async Task<bool> CurrentAsync(CancellationToken token) =>
            await CheckAsync(http, workspace, gameId, token) is { Enabled: true } allowed &&
            allowed.Notice == request.Notice && (await drafts.StateAsync(gameId, token)).Matches(request.Revision, revision);

        long? used = 0;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(50));
            if (!await CurrentAsync(limit.Token)) return Conflict();
            // The upstream idempotency key must not collide across users choosing the same request ID.
            var scoped = new BrokerRequest(Guid.ParseExact(receipt[..32], "N"), request.Revision, request.ReleaseRevision,
                deadline.UtcDateTime, request.Brief, selection, AssistantContract.MaximumTokens,
                options.Provider!, options.Model!, options.MaxCostMicros);
            limit.Token.ThrowIfCancellationRequested();
            used = null;
            var reply = await gateway.ProposeAsync(scoped, limit.Token);
            if (reply == null || !AssistantContract.Valid(scoped, reply))
                return ApiProblems.Problem(422, "suggestion-declined", "No usable changes were proposed.");
            used = reply.InputTokens + reply.OutputTokens;
            if (!await CurrentAsync(limit.Token)) return Conflict();
            return Results.Ok(new { request.RequestId, request.Revision, request.ReleaseRevision, reply.Summary, reply.Edits });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ApiProblems.Problem(504, "suggestion-timeout", "The assistant timed out. It won't retry automatically.");
        }
        finally
        {
            // Only a known pre-dispatch abort is free. With no verified USD receipt retain
            // the worst case. An uncertain upstream call can still be running until expiry.
            if (used.HasValue)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await admission.SettleAsync(receipt, used, cleanup.Token, used == 0 ? 0L : null);
            }
        }
    }
}
