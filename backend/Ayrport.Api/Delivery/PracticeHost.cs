using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Api.Storage;
using Ayrport.Application.Works;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>Only built-in code lives here. A project travels in memory after the parent verifies its frame.</summary>
internal static class PracticeHost
{
    private sealed record Kit(string Id, string Runtime, string Hash);
    private static readonly Lazy<Kit> Lantern = new(() => Load("lantern-v1", "lantern"));
    private static readonly Lazy<Kit> Ember = new(() => Load("ember-v1", "ember"));
    private static readonly Lazy<string> Bridge = new(() => Read("studio-practice.js"));

    private static string Read(string name)
    {
        using var stream = typeof(PracticeHost).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing built-in practice kit.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static Kit Load(string id, string name)
    {
        var runtime = Read($"studio-kit.{name}.js");
        return new(id, runtime, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(runtime))));
    }

    private static Kit? Find(string id) => id switch
    {
        "lantern-v1" => Lantern.Value,
        "ember-v1" => Ember.Value,
        _ => null
    };
    private static bool Enabled(HttpContext context, GameDeliverySettings delivery) =>
        delivery.Enabled && context.RequestServices.GetService<ProjectOptions>()?.Enabled == true &&
        !context.RequestServices.GetRequiredService<IOptions<ProcessingOptions>>().Value.WorkerEnabled;

    public static IResult Describe(HttpContext context, GameDeliverySettings delivery, string kit)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!Enabled(context, delivery) || Find(kit) is not { } entry) return Results.NotFound();
        return Results.Ok(new { origin = delivery.PracticeOrigin, kit, entry.Hash });
    }

    public static async Task ServeAsync(HttpContext context, GameDeliverySettings delivery)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        if (!Enabled(context, delivery) || request.Method != "GET" ||
            request.Headers.ContainsKey("Service-Worker") || request.Headers["Sec-Fetch-Dest"] == "serviceworker" ||
            request.QueryString.HasValue || request.Path.Value?.Split('/') is not ["", "kit", var id, var digest] ||
            Find(id) is not { } kit || digest != kit.Hash)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var code = kit.Runtime + "\n;\n" + Bridge.Value;
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
        response.Headers.ContentSecurityPolicy = $"default-src 'none'; frame-ancestors {delivery.AppOrigin}; " +
            $"script-src 'sha256-{hash}'; style-src 'unsafe-inline'; connect-src 'none'; form-action 'none'; " +
            "object-src 'none'; base-uri 'none'; worker-src 'none'; sandbox allow-scripts allow-same-origin";
        response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), display-capture=()";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.XContentTypeOptions = "nosniff";
        response.ContentType = "text/html; charset=utf-8";
        await response.WriteAsync($$"""
            <!doctype html><html lang="en"><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1"><title>Studio practice</title>
            <style>body{margin:0;background:#101624}canvas{display:block;width:100vw;height:100dvh;object-fit:contain;touch-action:none}</style>
            <body data-host="{{WebUtility.HtmlEncode(delivery.AppOrigin)}}" data-kit="{{kit.Id}}">
            <canvas tabindex="0" aria-label="Practice game"></canvas><script>{{code}}</script></body></html>
            """, context.RequestAborted);
    }
}
