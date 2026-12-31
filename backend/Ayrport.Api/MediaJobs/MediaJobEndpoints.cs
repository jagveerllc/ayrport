using System.Text.RegularExpressions;
using System.Text;
using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Common;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.MediaJobs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MediaRequest(Guid RequestId, string Notice, bool Approved, string Prompt,
    byte[]? Image = null, byte[]? Mask = null, string? Operation = null, bool Rights = false,
    string? Voice = null, string? Language = null, double? Pace = null)
{
    [JsonIgnore] public bool HasVoiceSettings => Voice != null || Language != null || Pace != null;
}

internal sealed record JobStatus(Guid Id, string Operation, string State, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool ChargePending, string Notice, string? Voice,
    string? Language, double? Pace, DateTimeOffset? RightsApprovedAt, DateTimeOffset? AcceptedAt, string? CandidateSha256, string? TranscriptSha256)
{
    public static JobStatus From(MediaJob job, bool chargePending = false) =>
        new(job.Id, job.Operation, job.State, job.Model, job.CreatedAt, job.ExpiresAt, chargePending,
            job.Notice, job.Voice, job.Language, job.Pace, job.RightsApprovedAt, job.AcceptedAt, job.CandidateSha256, job.TranscriptSha256);
}

internal sealed record JobPage(MediaOffer Capability, MediaOffer Audio, MediaOffer Voice, JobStatus[] Jobs, bool HasMore);

internal sealed class MediaJobEndpoints(AyrportDbContext db, MediaJobAccess access, MediaBudget budget)
{
    public static void Register(IServiceCollection services, IConfiguration config)
    {
        var settings = config.GetSection("StudioMedia:Jobs").Get<MediaJobOptions>() ?? new();
        services.AddSingleton(settings);
        services.AddSingleton(config.GetSection("ProviderBudget").Get<ProviderBudget>() ?? new());
        services.AddScoped<MediaJobAccess>();
        services.AddScoped<MediaBudget>();
        services.AddScoped<MediaJobEndpoints>();
        services.AddScoped<MediaJobRunner>();
        services.AddHttpClient<IMediaGateway, MediaGateway>().RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null
            });
        if (settings.Configured) services.AddHostedService<MediaJobWorker>();
    }

    public static void Map(WebApplication app)
    {
        var jobs = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/media-jobs")
            .RequireAuthorization();
        jobs.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (http.User.IsKey() || http.User.AgentId() != null || http.User.Subject() == null)
                return ApiProblems.NotFound();
            return await next(context);
        });
        jobs.MapGet("", (string workspaceId, Guid gameId, string? scope, int? page, HttpContext http,
            MediaJobEndpoints api, CancellationToken ct) =>
            api.ListAsync(new(workspaceId, gameId, http.User.Subject()!), scope, page ?? 1, ct)).LimitEdits();
        jobs.MapPost("", (string workspaceId, Guid gameId, MediaRequest request, HttpContext http,
            MediaJobEndpoints api, CancellationToken ct) =>
            api.QueueAsync(new(workspaceId, gameId, http.User.Subject()!), request, ct))
            .WithMetadata(new RequestSizeLimitAttribute(12 * 1024 * 1024)).LimitMediaUploads();
        jobs.MapGet("/{id:guid}", (string workspaceId, Guid gameId, Guid id, HttpContext http,
            MediaJobEndpoints api, CancellationToken ct) =>
            api.ReadAsync(new(workspaceId, gameId, http.User.Subject()!), id, false, ct)).LimitEdits();
        jobs.MapGet("/{id:guid}/result", (string workspaceId, Guid gameId, Guid id, HttpContext http,
            MediaJobEndpoints api, CancellationToken ct) =>
        {
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            return api.ReadAsync(new(workspaceId, gameId, http.User.Subject()!), id, true, ct);
        }).LimitMediaBytes();
        foreach (var action in new[] { "accept", "cancel" })
            jobs.MapPost("/{id:guid}/" + action, (string workspaceId, Guid gameId, Guid id, HttpContext http,
                MediaJobEndpoints api, CancellationToken ct) =>
                api.DecideAsync(new(workspaceId, gameId, http.User.Subject()!), id, action == "accept", ct)).LimitEdits();
    }

    private IQueryable<MediaJob> Owned(JobOwner owner) => db.Set<MediaJob>().Where(j =>
        j.GameId == owner.Game && j.WorkspaceId == owner.Workspace && j.Subject == owner.Actor);

    // Read only metadata. The sweep may run a few minutes after access to the bytes ends.
    private IQueryable<JobStatus> Statuses(IQueryable<MediaJob> jobs) =>
        jobs.Select(j => new JobStatus(j.Id, j.Operation,
            j.ExpiresAt > DateTimeOffset.UtcNow || j.Bytes == 0 ? j.State :
            j.State == "running" && j.Dispatched ? "uncertain" : "expired", j.Model, j.CreatedAt, j.ExpiresAt,
            db.Set<MediaCharge>().Any(c => c.Id == j.Id && c.Unconfirmed &&
                (j.State != "running" || c.Until <= DateTimeOffset.UtcNow)),
            j.Notice, j.Voice, j.Language, j.Pace, j.RightsApprovedAt, j.AcceptedAt, j.CandidateSha256, j.TranscriptSha256));

    private async Task<IResult> ListAsync(JobOwner owner, string? scope, int page, CancellationToken ct)
    {
        const int size = 50;
        if (await access.OfferAsync(owner, ct) is not { } offers) return ApiProblems.NotFound();
        if (page < 1 || page > int.MaxValue / size || scope is not (null or "image" or "audio" or "voice"))
            return ApiProblems.Invalid("Choose a valid media scope and page.");

        var jobs = Owned(owner).AsNoTracking();
        if (scope != null)
            jobs = jobs.Where(j => j.Operation == scope || scope == "image" && j.Operation == "edit");

        // Keep the original recent-history order for unscoped callers. In editors, keep work in progress
        // and retained candidates ahead of terminal history, even after a burst of failed requests.
        var ordered = scope == null ? jobs.OrderByDescending(j => j.CreatedAt) :
            jobs.OrderBy(j => j.ExpiresAt <= DateTimeOffset.UtcNow ? 3 :
                    j.State == "reserved" || j.State == "running" || j.State == "checking" ? 0 :
                    j.State == "ready" ? 1 : j.State == "accepted" ? 2 : 3)
                .ThenByDescending(j => j.CreatedAt);
        var rows = await Statuses(ordered.ThenByDescending(j => j.Id).Skip((page - 1) * size).Take(size + 1))
            .ToArrayAsync(ct);
        return Results.Ok(new JobPage(offers.Capability, offers.Audio, offers.Voice,
            rows.Length > size ? rows[..size] : rows, rows.Length > size));
    }

    private async Task<IResult> ReadAsync(JobOwner owner, Guid id, bool result, CancellationToken ct)
    {
        if (await access.OfferAsync(owner, ct) is not { } offers) return ApiProblems.NotFound();
        var owned = Owned(owner).AsNoTracking();
        if (result)
        {
            var row = await owned.Where(j => j.Id == id && j.ExpiresAt > DateTimeOffset.UtcNow &&
                (j.State == "ready" || j.State == "accepted"))
                .Select(j => new { j.Operation, j.Notice, j.Candidate, j.TranscriptSha256 }).SingleOrDefaultAsync(ct);
            if (row?.Candidate == null || offers.For(row.Operation) is not { Enabled: true } offer ||
                row.Notice != offer.Notice ||
                row.Operation == "voice" && !await access.HasTranscriptAsync(owner, row.TranscriptSha256, ct)) return ApiProblems.NotFound();
            return Results.Bytes(row.Candidate, row.Operation is "audio" or "voice" ? "audio/wav" : "image/png");
        }
        var status = await Statuses(owned.Where(j => j.Id == id)).SingleOrDefaultAsync(ct);
        return status == null ? ApiProblems.NotFound() : Results.Ok(status);
    }

    private static bool SafePrompt(string text) =>
        PlainText.Fits(text, 800) && !ProviderInputs.Sensitive(text) &&
        text.IndexOfAny(['<', '>', '\u202d', '\u202e']) < 0 &&
        !Regex.IsMatch(text, @"https?://|javascript:|data:|\]\(|```|\b(?:pornography|pornographic|explicit sex|gore|impersonate)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private async Task<IResult> QueueAsync(JobOwner owner, MediaRequest input, CancellationToken ct)
    {
        // Existing image clients infer the operation from the presence of a canvas and mask.
        var operation = input.Operation ?? (input.Image == null && input.Mask == null ? "image" : "edit");
        if ((await access.OfferAsync(owner, ct))?.For(operation) is not { Enabled: true } offer)
            return ApiProblems.NotFound();
        if (input.Notice != offer.Notice) return Conflict();
        if (!input.Approved || !input.Rights || input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Prompt) ||
            !SafePrompt(input.Prompt))
            return ApiProblems.Invalid("Approve a short general-audience prompt.");
        var clip = operation is "audio" or "voice";
        if (clip && !JobAudio.Allowed(input, offer))
            return ApiProblems.Invalid("Approve rights for an original clip or one paragraph with an approved voice.");
        var size = operation == "edit" ? JobImage.Size(input.Image) : null;
        if (!clip && (input.HasVoiceSettings || operation == "edit" && (size == null || JobImage.Size(input.Mask) != size) ||
            operation == "image" && (input.Image != null || input.Mask != null)))
            return ApiProblems.Invalid("Provide both a PNG and its same-size PNG mask for edits, up to 4 MiB each.");

        var bytes = Math.Max(clip ? JobAudio.Maximum : JobImage.Maximum, Encoding.UTF8.GetByteCount(input.Prompt) +
            (input.Image?.Length ?? 0) + (input.Mask?.Length ?? 0));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await access.LockAsync(owner, operation, input.Notice, ct) is not { } grant) return ApiProblems.NotFound();
        var transcript = operation == "voice" ? MediaCharge.Hash(input.Prompt) : null;
        if (transcript != null && !await access.HasTranscriptAsync(owner, transcript, ct))
            return ApiProblems.Invalid("Choose a line from a saved .txt or .md file.");
        if (!await RetainedStorage.FitsAsync(db, owner.Workspace, bytes, grant.StorageLimit, ct))
            return ApiProblems.Problem(402, "storage-quota-exceeded", "The workspace storage limit has been reached.");

        var now = await budget.LockAsync(ct);
        var charge = new MediaCharge
        {
            Id = Guid.NewGuid(), Person = MediaCharge.Hash(owner.Actor), Workspace = MediaCharge.Hash(owner.Workspace),
            Request = MediaCharge.Hash($"{owner.Actor}:{input.RequestId:D}"),
            CostMicros = offer.MaxCostMicros, CreatedAt = now, Until = now.AddMinutes(5)
        };
        if (await db.Set<MediaCharge>().AnyAsync(c => c.Request == charge.Request, ct)) return Conflict();
        if (await budget.PendingAsync(charge.Person, now, ct) is { } pending)
            return ApiProblems.Problem(429, "media-job-charge-pending",
                $"A media charge is pending. Ask the operator to check reference {pending:D} before retrying.");
        if (!await budget.FitsAsync(charge, offer.MaxCostMicros, now, ct))
            return ApiProblems.Problem(429, "media-job-limit", "The provider allowance is unavailable. Check pending jobs.");
        var job = new MediaJob
        {
            Id = charge.Id, Subject = owner.Actor, WorkspaceId = owner.Workspace, GameId = owner.Game,
            Operation = operation, Model = offer.Model!, Notice = input.Notice, RightsApprovedAt = now,
            Voice = input.Voice, Language = input.Language, Pace = input.Pace,
            TranscriptSha256 = transcript,
            Prompt = input.Prompt, Source = input.Image, Mask = input.Mask, Width = size?.Width, Height = size?.Height,
            Bytes = bytes, CreatedAt = now, ExpiresAt = charge.Until.Value
        };
        db.Add(job);
        db.Add(charge);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted(value: JobStatus.From(job));
    }

    private async Task<IResult> DecideAsync(JobOwner owner, Guid id, bool accept, CancellationToken ct)
    {
        if (await access.OfferAsync(owner, ct) is not { } offers) return ApiProblems.NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Preserve the title-before-job lock order also used by dispatch and verification.
        if (accept)
        {
            var operation = await Owned(owner).Where(j => j.Id == id).Select(j => j.Operation).SingleOrDefaultAsync(ct);
            if (operation == null || offers.For(operation) is not { Enabled: true } offer ||
                await access.LockAsync(owner, operation, offer.Notice!, ct) == null) return ApiProblems.NotFound();
        }
        var job = await db.Set<MediaJob>().FromSql($"""
            SELECT * FROM "MediaJobs" WHERE "Id" = {id} AND "Subject" = {owner.Actor}
                AND "GameId" = {owner.Game} AND "WorkspaceId" = {owner.Workspace} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (job == null) return ApiProblems.NotFound();
        if (accept)
        {
            if (job.State != "ready" || job.Notice != offers.For(job.Operation).Notice || job.ExpiresAt <= DateTimeOffset.UtcNow ||
                job.Operation == "voice" && !await access.HasTranscriptAsync(owner, job.TranscriptSha256, ct))
                return Conflict();
            job.State = "accepted";
            job.AcceptedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            if (job.State is not ("reserved" or "running" or "checking" or "ready")) return Conflict();
            if (!job.Dispatched) await budget.ReleaseAsync(job.Id, ct);
            job.Discard(job.State == "ready" ? "rejected" : "canceled");
        }
        var pending = job.Dispatched && await db.Set<MediaCharge>().AnyAsync(c => c.Id == job.Id && c.Unconfirmed, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(JobStatus.From(job, pending));
    }

    private static IResult Conflict() =>
        ApiProblems.Problem(409, "media-job-conflict", "Review the current job and provider terms before continuing.");
}
