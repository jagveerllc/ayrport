using System.Text;
using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Api.Suggestions;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.MediaJobs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MediaRequest(Guid RequestId, string Notice, bool Approved, string Prompt,
    byte[]? Image = null, byte[]? Mask = null);

internal sealed record JobStatus(Guid Id, string Operation, string State, string Model,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool ChargePending)
{
    public static JobStatus From(MediaJob job, bool chargePending = false) =>
        new(job.Id, job.Operation, job.State, job.Model, job.CreatedAt, job.ExpiresAt, chargePending);
}

internal sealed class MediaJobEndpoints(AyrportDbContext db, MediaJobAccess access, MediaBudget budget,
    MediaJobOptions options)
{
    public static void Register(IServiceCollection services, IConfiguration config)
    {
        var settings = config.GetSection("StudioMedia:Jobs").Get<MediaJobOptions>() ?? new();
        services.AddSingleton(settings);
        services.AddScoped<MediaJobAccess>();
        services.AddScoped<MediaBudget>();
        services.AddScoped<MediaJobEndpoints>();
        services.AddScoped<MediaJobRunner>();
        services.AddHttpClient<IImageGateway, ImageGateway>().RemoveAllLoggers()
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
        jobs.MapGet("", (string workspaceId, Guid gameId, HttpContext http, MediaJobEndpoints api, CancellationToken ct) =>
            api.ReadAsync(new(workspaceId, gameId, http.User.Subject()!), null, false, ct)).LimitEdits();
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

    private async Task<IResult> ReadAsync(JobOwner owner, Guid? id, bool result, CancellationToken ct)
    {
        if (await access.OfferAsync(owner, ct) is not { } capability) return ApiProblems.NotFound();
        var owned = Owned(owner).AsNoTracking();
        if (result)
        {
            if (!capability.Enabled) return ApiProblems.NotFound();
            var bytes = await owned.Where(j => j.Id == id && j.ExpiresAt > DateTimeOffset.UtcNow &&
                (j.State == "ready" || j.State == "accepted") && j.Notice == capability.Notice)
                .Select(j => j.Candidate).SingleOrDefaultAsync(ct);
            return bytes == null ? ApiProblems.NotFound() : Results.Bytes(bytes, "image/png");
        }
        // Read only metadata. The sweep may run a few minutes after access to the bytes ends.
        if (id != null) owned = owned.Where(j => j.Id == id);
        var statuses = owned.OrderByDescending(j => j.CreatedAt).Select(j => new JobStatus(j.Id, j.Operation,
            j.ExpiresAt > DateTimeOffset.UtcNow || j.Bytes == 0 ? j.State :
            j.State == "running" && j.Dispatched ? "uncertain" : "expired", j.Model, j.CreatedAt, j.ExpiresAt,
            db.Set<MediaCharge>().Any(c => c.Id == j.Id && c.Unconfirmed &&
                (j.State != "running" || c.Until <= DateTimeOffset.UtcNow))));
        if (id == null) return Results.Ok(new { capability, jobs = await statuses.Take(50).ToArrayAsync(ct) });
        var status = await statuses.SingleOrDefaultAsync(ct);
        return status == null ? ApiProblems.NotFound() : Results.Ok(status);
    }

    private async Task<IResult> QueueAsync(JobOwner owner, MediaRequest input, CancellationToken ct)
    {
        if (await access.OfferAsync(owner, ct) is not { Enabled: true } offer) return ApiProblems.NotFound();
        if (input.Notice != offer.Notice) return Conflict();
        if (!input.Approved || input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Prompt) ||
            input.Prompt.Length > 800 || !SuggestionTask.Safe(input.Prompt))
            return ApiProblems.Invalid("Approve a short general-audience prompt.");
        var size = JobImage.Size(input.Image);
        if ((input.Image != null || input.Mask != null) && (size == null || JobImage.Size(input.Mask) != size))
            return ApiProblems.Invalid("Provide both a PNG and its same-size PNG mask, up to 4 MiB each.");

        var bytes = Math.Max(JobImage.Maximum, Encoding.UTF8.GetByteCount(input.Prompt) +
            (input.Image?.Length ?? 0) + (input.Mask?.Length ?? 0));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await access.LockAsync(owner, input.Notice, ct) is not { } grant) return ApiProblems.NotFound();
        if (!await RetainedStorage.FitsAsync(db, owner.Workspace, bytes, grant.Limit("retained_bytes_mb"), ct))
            return ApiProblems.Problem(402, "storage-quota-exceeded", "The workspace storage limit has been reached.");

        var now = await budget.LockAsync(ct);
        var charge = new MediaCharge
        {
            Id = Guid.NewGuid(), Person = MediaCharge.Hash(owner.Actor), Workspace = MediaCharge.Hash(owner.Workspace),
            Request = MediaCharge.Hash($"{owner.Actor}:{input.RequestId:D}"),
            CostMicros = options.MaxCostMicros, CreatedAt = now, Until = now.AddMinutes(5)
        };
        if (await db.Set<MediaCharge>().AnyAsync(c => c.Request == charge.Request, ct)) return Conflict();
        if (await budget.PendingAsync(charge.Person, now, ct) is { } pending)
            return ApiProblems.Problem(429, "media-job-charge-pending",
                $"A media charge is pending. Ask the operator to check reference {pending:D} before retrying.");
        if (!await budget.FitsAsync(charge, now, ct))
            return ApiProblems.Problem(429, "media-job-limit", "The provider allowance is unavailable. Check pending jobs.");
        var job = new MediaJob
        {
            Id = charge.Id, Subject = owner.Actor, WorkspaceId = owner.Workspace, GameId = owner.Game,
            Operation = size == null ? "image" : "edit", Model = options.Model!, Notice = input.Notice,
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
        if (await access.OfferAsync(owner, ct) is not { } offer) return ApiProblems.NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (accept && (!offer.Enabled || await access.LockAsync(owner, offer.Notice!, ct) == null))
            return ApiProblems.NotFound();
        var job = await db.Set<MediaJob>().FromSql($"""
            SELECT * FROM "MediaJobs" WHERE "Id" = {id} AND "Subject" = {owner.Actor}
                AND "GameId" = {owner.Game} AND "WorkspaceId" = {owner.Workspace} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (job == null) return ApiProblems.NotFound();
        if (accept)
        {
            if (job.State != "ready" || job.Notice != offer.Notice || job.ExpiresAt <= DateTimeOffset.UtcNow)
                return Conflict();
            job.State = "accepted";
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
