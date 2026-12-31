using Microsoft.Extensions.Primitives;

namespace Ayrport.Api.Delivery;

/// <summary>
/// What a work's address answers besides the bytes: the same as the format's own player, so that no way to a work has weaker rules
/// than another (SEC-3, SEC-6, SEC-11, SEC-19). A published work, a preview and a private test get the same.
/// </summary>
internal static class WorkHeaders
{
    /// <summary>What the frame of a work may do. The same is in the policy, for a page that gets out of the frame.</summary>
    internal const string Sandbox = "allow-scripts allow-same-origin allow-forms allow-pointer-lock";

    /// <summary>For an answer that isn't a file of the work. Without it, a frame with that answer would be a way out.</summary>
    internal const string Nothing = "default-src 'none'; sandbox";

    /// <summary>What no page at a work's address may use, whatever a work asks the browser for.</summary>
    private static readonly string Closed = string.Join(", ", new[]
    {
        "camera", "microphone", "geolocation", "display-capture", "midi", "usb", "serial", "hid", "payment",
        "publickey-credentials-get", "publickey-credentials-create", "clipboard-read", "picture-in-picture",
        // Not for safety: in some browsers such a request never reaches a player that is a web page (RUN-24).
        "sync-xhr"
    }.Select(name => name + "=()"));

    /// <summary>
    /// Call it at the last moment, because a problem clears what was set before. What an answer set itself stays: the engine files
    /// have rules of their own.
    /// </summary>
    internal static void Protect(IHeaderDictionary headers, WorkDeliverySettings delivery)
    {
        headers["Connection-Allowlist"] = delivery.Connections;
        headers["X-DNS-Prefetch-Control"] = "off";
        headers["Permissions-Policy"] = Closed;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        // An agent cluster (and, where the browser can, a process) per origin rather than per site, and no document.domain.
        headers["Origin-Agent-Cluster"] = "?1";
        Add("Cross-Origin-Resource-Policy", "same-origin");
        Add("Cache-Control", "no-store");
        Add("Content-Security-Policy", Nothing);

        void Add(string name, string value)
        {
            if (StringValues.IsNullOrEmpty(headers[name])) headers[name] = value;
        }
    }

    /// <summary>
    /// A request that no work may make: a page outside of its frame (SEC-20), or a worker that can go on after the work was closed.
    /// The one service worker is Ayrport's.
    /// </summary>
    internal static bool IsRefused(HttpRequest request)
    {
        var purpose = request.Headers["Sec-Fetch-Dest"].ToString();
        if (purpose is "document" or "sharedworker") return true;
        var worker = purpose is "serviceworker" || request.Headers.ContainsKey("Service-Worker");
        return worker && !LaunchPages.IsWorker(request.Path);
    }

    /// <summary>How a file with this type is sent (RUN-5, SEC-11).</summary>
    internal static string Answer(string type)
    {
        if (type is "application/pdf" or "text/pdf") return "application/octet-stream";
        return type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml" or "image/svg+xml" ||
            type.EndsWith("+json", StringComparison.Ordinal) || type.EndsWith("+xml", StringComparison.Ordinal)
            ? type + "; charset=utf-8" : type;
    }
}
