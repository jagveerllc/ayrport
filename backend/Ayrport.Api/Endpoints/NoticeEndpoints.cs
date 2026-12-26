using System.Security.Cryptography;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public sealed record ConfirmNoticeBody(string? ContentNotes);

/// <summary>
/// A choice to see a title, never a right to it and no check of someone's age. A host-only session cookie holds the title,
/// its notes and the person in one hash, so other notes or another person ask again. The server keeps nothing.
/// </summary>
public sealed class NoticeConfirmations(IHttpContextAccessor context) : INoticeConfirmations
{
    private static string Key(Guid gameId) => $"ayrport-notice-{gameId:N}";

    private static string Choice(Guid gameId, string notice, string? subject) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{gameId:N}.{notice}.{subject}")));

    public bool Confirmed(Guid gameId, string notice, string? subject) =>
        context.HttpContext?.Request.Cookies[Key(gameId)] == Choice(gameId, notice, subject);

    public void Confirm(Guid gameId, string notice, string? subject)
    {
        var http = context.HttpContext ?? throw new InvalidOperationException("Only a request can confirm a notice.");
        http.Response.Cookies.Append(Key(gameId), Choice(gameId, notice, subject),
            new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/api" });
    }
}

public static class NoticeEndpoints
{
    public static void MapNoticeEndpoints(this WebApplication app) =>
        app.MapPost("/api/games/{gameId:guid}/acknowledge", async (Guid gameId, ConfirmNoticeBody? body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new ConfirmNoticeCommand(gameId, http.User.Subject(), body?.ContentNotes), ct)
                ? Results.NoContent() : ApiProblems.NotFound()).LimitCatalog()
            .WithMetadata(new RequestSizeLimitAttribute(16 * 1024));
}
