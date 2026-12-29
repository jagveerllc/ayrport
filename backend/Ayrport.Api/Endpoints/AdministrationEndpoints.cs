using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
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
    private sealed record Change(Guid ItemId, string Revision, string Reason, Guid RequestId);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void UseAdministration(this WebApplication app, string instanceId)
    {
        var options = app.Services.GetRequiredService<AdministrationOptions>();
        if (!options.Enabled) return;

        var manifest = JsonSerializer.SerializeToUtf8Bytes(Manifest(instanceId), Wire);
        var manifestHash = Convert.ToHexStringLower(SHA256.HashData(manifest));
        var endpoints = app.MapGroup("/internal/administration/v1").ExcludeFromDescription();
        endpoints.MapGet("/manifest", () => Results.Bytes(manifest, "application/json"))
            .WithMetadata(new Capability("manifest"));
        endpoints.MapGet("/resources/titles", async (HttpContext http, string? q, string? cursor,
            ISender sender, CancellationToken ct) =>
        {
            var actor = http.Features.GetRequiredFeature<Delegation>();
            var page = await sender.Send(new ListSelectionsQuery(actor.Subject, q, cursor), ct);
            return page == null ? ApiProblems.NotFound() : Results.Json(page, Wire);
        }).WithMetadata(new Capability("titles.read"));
        endpoints.MapPost("/resources/titles/actions/feature", (HttpContext http, ISender sender, CancellationToken ct) =>
            ChangeAsync(http, sender, true, ct)).WithMetadata(new Capability("titles.feature"));
        endpoints.MapPost("/resources/titles/actions/unfeature", (HttpContext http, ISender sender, CancellationToken ct) =>
            ChangeAsync(http, sender, false, ct)).WithMetadata(new Capability("titles.unfeature"));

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
                    digest != manifestHash) ||
                !await http.RequestServices.GetRequiredService<AdministrationAccess>().AdmitsAsync(jwt.Subject, http.RequestAborted))
            {
                await Denied().ExecuteAsync(http);
                return;
            }
            jwt.TryGetPayloadValue<string>("request_id", out var id);
            jwt.TryGetPayloadValue<string>("body_sha256", out var hash);
            http.Features.Set(new Delegation(jwt.Subject, id, hash));
            request.Headers.Remove("Authorization");
            await next(http);
        });
    }

    private static IResult Denied() =>
        ApiProblems.Problem(403, "administration-denied", "The delegated operation was refused.");

    private static async Task<IResult> ChangeAsync(HttpContext http, ISender sender, bool featured, CancellationToken ct)
    {
        var actor = http.Features.GetRequiredFeature<Delegation>();
        const int maxBytes = 8192;
        if (!http.Request.HasJsonContentType() || http.Request.ContentLength > maxBytes)
            return ApiProblems.Invalid("Send a JSON change of at most 8192 bytes.");
        var bytes = new byte[maxBytes + 1];
        var size = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
        if (size > maxBytes) return ApiProblems.Invalid("Send a JSON change of at most 8192 bytes.");
        if (Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, size))) != actor.BodyHash)
            return Denied();
        Change? body;
        try
        {
            body = JsonSerializer.Deserialize<Change>(bytes.AsSpan(0, size), Wire);
        }
        catch (JsonException) { body = null; }
        if (body == null) return ApiProblems.Invalid("Send a title, revision, reason and request ID.");
        if (body.RequestId.ToString("D") != actor.RequestId) return Denied();

        var result = await sender.Send(new SelectTitleCommand(actor.Subject, body.ItemId, body.Revision,
            featured, body.Reason, body.RequestId), ct);
        return result.Outcome switch
        {
            SelectionOutcome.Applied => Results.Json(new
            {
                body.RequestId, Status = "applied", Message = featured ? "Title featured." : "Title removed from the featured collection.",
                result.Revision
            }, Wire),
            SelectionOutcome.Stale => ApiProblems.Problem(409, "stale-revision", "This title changed. Refresh the list."),
            SelectionOutcome.RequestConflict => ApiProblems.Problem(409, "request-conflict", "This request ID has already been used."),
            SelectionOutcome.NotFeaturable => ApiProblems.Problem(409, "not-featurable", "This title cannot be featured."),
            _ => ApiProblems.NotFound()
        };
    }

    private static object Manifest(string instanceId) => new
    {
        Version = 1, InstanceId = instanceId, Resources = new[]
        {
            new
            {
                Id = "titles", Label = "Titles", Description = "Select public, general-audience titles for the featured collection.",
                Columns = new[]
                {
                    new { Key = "title", Label = "Title" }, new { Key = "maker", Label = "Creator" },
                    new { Key = "status", Label = "Selection" }
                },
                Actions = new[]
                {
                    new { Id = "feature", Label = "Feature", Description = "Add this eligible title to the featured collection.", RequiresReason = true },
                    new { Id = "unfeature", Label = "Unfeature", Description = "Remove this title from the featured collection.", RequiresReason = true }
                }
            }
        }
    };
}
