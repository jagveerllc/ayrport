using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Jams;
using MediatR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Private service-to-service operations. Verify a separate credential for exactly the matched operation before
/// Accounts sees the request. Never put the delegated identity into the user's principal or a public token scheme.
/// </summary>
internal static class AdministrationEndpoints
{
    private sealed record Capability(string Name);
    private sealed record Delegation(string Subject, string? RequestId, string? BodyHash);
    internal sealed class SignedRequest(IHttpContextAccessor http) : IAdministrationDelegation
    {
        public bool Authorizes(string subject, string capability) =>
            http.HttpContext is { } context && context.Features.Get<Delegation>()?.Subject == subject &&
            context.GetEndpoint()?.Metadata.GetMetadata<Capability>()?.Name == capability;
    }
    private sealed record Change(string ItemId, string Revision, string Reason, Guid RequestId,
        Dictionary<string, string>? Values = null);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void UseAdministration(this WebApplication app, string instanceId)
    {
        var options = app.Services.GetRequiredService<AdministrationOptions>();
        if (!options.Enabled) return;

        var jamsEnabled = options.JamsEnabled && !app.Services.GetRequiredService<FoundingCatalogOptions>().Enabled;
        var manifest = JsonSerializer.SerializeToUtf8Bytes(Manifest(instanceId, jamsEnabled), Wire);
        var manifestHash = Convert.ToHexStringLower(SHA256.HashData(manifest));
        var endpoints = app.MapGroup("/internal/administration/v1").ExcludeFromDescription();
        endpoints.MapGet("/manifest", () => Results.Bytes(manifest, "application/json"))
            .WithMetadata(new Capability("manifest"));
        endpoints.MapGet("/resources/titles", async (HttpContext http, string? q, string? cursor, string? view,
            ISender sender, CancellationToken ct) =>
        {
            var actor = http.Features.GetRequiredFeature<Delegation>();
            var page = await sender.Send(new ListSelectionsQuery(actor.Subject, q, cursor, view), ct);
            return page == null ? ApiProblems.NotFound() : Results.Json(page, Wire);
        }).WithMetadata(new Capability("titles.read"));
        void Action(string resource, string action)
        {
            var capability = resource + "." + action;
            endpoints.MapPost($"/resources/{resource}/actions/{action}",
                (HttpContext http, ISender sender, CancellationToken ct) => ChangeAsync(http, sender, capability, ct))
                .WithMetadata(new Capability(capability));
        }
        Action("titles", "feature");
        Action("titles", "unfeature");
        if (jamsEnabled)
        {
            foreach (var resource in new[] { "jams", "jam-entries" })
                endpoints.MapGet("/resources/" + resource, async (HttpContext http, string? q, string? cursor, string? view,
                    ISender sender, CancellationToken ct) =>
                {
                    if (view != null) return ApiProblems.Invalid("This list has no views.");
                    var actor = http.Features.GetRequiredFeature<Delegation>();
                    var page = await sender.Send(new ListManagedJams(actor.Subject, resource == "jam-entries", q, cursor), ct);
                    return page == null ? ApiProblems.NotFound() : Results.Json(page, Wire);
                }).WithMetadata(new Capability(resource + ".read"));
            Action("jams", "create");
            Action("jams", "edit");
            Action("jams", "delete");
            Action("jam-entries", "remove");
        }

        var handler = new JsonWebTokenHandler { MaximumTokenSizeInBytes = 8192 };
        var validation = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true, RequireSignedTokens = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(options.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true, ValidIssuer = "administration",
            ValidateAudience = true, ValidAudience = "administration:" + instanceId,
            IgnoreTrailingSlashWhenValidatingAudience = false, ValidateLifetime = true,
            RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(5)
        };
        app.Use(async (http, next) =>
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<Capability>() is not { } capability)
            {
                await next(http);
                return;
            }
            http.Response.Headers.CacheControl = "private, no-store";
            var request = http.Request;
            if (request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Sec-Fetch-Site") ||
                !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) ||
                !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
                header.Parameter is not { Length: > 0 } raw ||
                await handler.ValidateTokenAsync(raw, validation) is not { IsValid: true, SecurityToken: JsonWebToken jwt } ||
                jwt.IsEncrypted || !jwt.Audiences.SequenceEqual([validation.ValidAudience]) ||
                jwt.Azp != "administration" || jwt.IssuedAt != jwt.ValidFrom ||
                jwt.ValidTo - jwt.IssuedAt != TimeSpan.FromSeconds(45) ||
                !Guid.TryParseExact(jwt.Id, "D", out var jti) || jti == Guid.Empty ||
                !jwt.TryGetPayloadValue<string>("instance", out var instance) || instance != instanceId)
            {
                await ApiProblems.SignInRequired().ExecuteAsync(http);
                return;
            }
            if (!jwt.TryGetPayloadValue<string>("capability", out var grant) || grant != capability.Name ||
                capability.Name != "manifest" && (!jwt.TryGetPayloadValue<string>("manifest_sha256", out var digest) ||
                    digest != manifestHash))
            {
                await Denied().ExecuteAsync(http);
                return;
            }
            jwt.TryGetPayloadValue<string>("request_id", out var id);
            jwt.TryGetPayloadValue<string>("body_sha256", out var hash);
            http.Features.Set(new Delegation(jwt.Subject, id, hash));
            request.Headers.Remove("Authorization");
            if (!await http.RequestServices.GetRequiredService<AdministrationAccess>()
                .AdmitsAsync(jwt.Subject, capability.Name, http.RequestAborted))
            {
                await Denied().ExecuteAsync(http);
                return;
            }
            await next(http);
        });
    }

    private static IResult Denied() =>
        ApiProblems.Problem(403, "administration-denied", "The delegated operation was refused.");

    private static async Task<IResult> ChangeAsync(HttpContext http, ISender sender, string capability, CancellationToken ct)
    {
        var actor = http.Features.GetRequiredFeature<Delegation>();
        const int maxBytes = 32 * 1024;
        if (!http.Request.HasJsonContentType() || http.Request.ContentLength > maxBytes)
            return ApiProblems.Invalid("Send a JSON change of at most 32 KiB.");
        var bytes = new byte[maxBytes + 1];
        var size = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
        if (size > maxBytes) return ApiProblems.Invalid("Send a JSON change of at most 32 KiB.");
        if (Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, size))) != actor.BodyHash)
            return Denied();
        Change? body;
        try
        {
            body = JsonSerializer.Deserialize<Change>(bytes.AsSpan(0, size), Wire);
        }
        catch (JsonException) { body = null; }
        if (body == null) return ApiProblems.Invalid("Send an item ID, revision, reason and request ID.");
        if (body.RequestId.ToString("D") != actor.RequestId) return Denied();

        SelectionResult result;
        if (capability is "titles.feature" or "titles.unfeature")
        {
            if (body.Values != null || !Guid.TryParseExact(body.ItemId, "D", out var title))
                return ApiProblems.Invalid("Send a title ID without extra fields.");
            result = await sender.Send(new SelectTitleCommand(actor.Subject, title, body.Revision,
                capability == "titles.feature", body.Reason, body.RequestId), ct);
        }
        else
            result = await sender.Send(new ManageJam(actor.Subject, capability.Split('.')[1], body.ItemId,
                body.Revision, body.Reason, body.RequestId, body.Values), ct);
        return result.Outcome switch
        {
            SelectionOutcome.Applied => Results.Json(new
            {
                body.RequestId, Status = "applied", Message = capability switch
                {
                    "titles.feature" => "Title featured.",
                    "titles.unfeature" => "Title removed from the featured collection.",
                    "jams.create" => "Jam created.",
                    "jams.edit" => "Jam updated.",
                    "jams.delete" => "Jam deleted.",
                    "jam-entries.remove" => "Entry removed from the jam.",
                    _ => throw new InvalidOperationException()
                },
                result.Revision
            }, Wire),
            SelectionOutcome.Stale => ApiProblems.Problem(409, "stale-revision", "This item changed. Refresh the list."),
            SelectionOutcome.RequestConflict => ApiProblems.Problem(409, "request-conflict", "This request ID has already been used."),
            SelectionOutcome.NotFeaturable => ApiProblems.Problem(409, "not-featurable", "This title cannot be featured."),
            _ => ApiProblems.NotFound()
        };
    }

    private sealed record Field(string Key, string Label, string Type, bool Required, int MaxLength);
    private static readonly Field[] JamFields =
    [
        new("title", "Title", "text", true, 80),
        new("theme", "Theme", "text", true, 160),
        new("description", "Description", "textarea", false, 2000),
        new("startsAt", "Starts at", "datetime", true, 35),
        new("endsAt", "Entries close", "datetime", true, 35),
        new("votingEndsAt", "Voting ends", "datetime", true, 35)
    ];

    // Views (tabs) and the kind of an action only arrange what the console shows. They grant nothing.
    private static object Manifest(string instanceId, bool jams)
    {
        var resources = new List<object>
        {
            new
            {
                Id = "titles", Label = "Titles", Description = "Select public, general-audience titles to feature. For retired creator titles, copy the payment search into Accounts to check for purchases. In Remixes, search by source or copy ID to review related titles individually.",
                Columns = new[]
                {
                    new { Key = "title", Label = "Title or payment search" }, new { Key = "maker", Label = "Creator" },
                    new { Key = "status", Label = "Selection" }, new { Key = "retiredAt", Label = "Retired at (UTC)" }
                },
                Actions = new[]
                {
                    new { Id = "feature", Label = "Feature", Description = "Add this eligible title to the featured collection.", RequiresReason = false },
                    new { Id = "unfeature", Label = "Unfeature", Description = "Remove this title from the featured collection.", RequiresReason = false }
                },
                Views = new[]
                {
                    new { Id = "featured", Label = "Featured" }, new { Id = "available", Label = "Not featured" },
                    new { Id = "retired", Label = "Retired creator titles" },
                    new { Id = "remixes", Label = "Remixes" }
                }
            }
        };
        if (jams)
        {
            resources.Add(new
            {
                Id = "jams", Label = "Game jams", Description = "Manage dates and themes. Upcoming themes are confidential.",
                Columns = JamFields.Select(f => new { f.Key, f.Label }).Append(new { Key = "phase", Label = "Phase" })
                    .OrderBy(c => c.Key switch { "title" => 0, "phase" => 1, "description" => 3, _ => 2 }),
                Actions = new object[]
                {
                    new { Id = "create", Label = "Create jam", Description = "Add a jam to the public calendar.", RequiresReason = false, Fields = JamFields, Kind = "create" },
                    new { Id = "edit", Label = "Edit jam", Description = "Update the theme, dates or description.", RequiresReason = false, Fields = JamFields },
                    new { Id = "delete", Label = "Delete jam", Description = "Delete the jam, its entries and votes. Games remain.", RequiresReason = true, Kind = "remove" }
                }
            });
            resources.Add(new
            {
                Id = "jam-entries", Label = "Jam entries", Description = "Find entries by jam title and remove an entry by game ID.",
                Columns = new[]
                {
                    new { Key = "jam", Label = "Jam" }, new { Key = "work", Label = "Game ID" },
                    new { Key = "enteredAt", Label = "Entered at" }
                },
                Actions = new[]
                {
                    new { Id = "remove", Label = "Remove entry", Description = "Remove this entry and its votes. The game remains.", RequiresReason = true, Kind = "remove" }
                }
            });
        }
        return new { Version = 1, InstanceId = instanceId, Resources = resources };
    }
}
