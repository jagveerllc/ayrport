using System.Text.Json.Serialization;
using Jagveer.Platform.Runtime.Outbound;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Mcp;

/// <summary><c>Assistants</c>: what assistants may bring from their chats (docs/configuration.md).</summary>
public sealed class AssistantOptions
{
    public const string SectionName = "Assistants";

    /// <summary>
    /// Where a chatbot keeps the files of a chat: ChatGPT's, unless set. A host includes everything below it. Nothing else
    /// is fetched, or a page that an assistant read could make it send a chat's contents to an address of its choice.
    /// </summary>
    public string[]? FileHosts { get; init; }

    public bool Lists(Uri url) => url.Scheme == Uri.UriSchemeHttps && (FileHosts ?? ["oaiusercontent.com"]).Any(host =>
        url.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) ||
        url.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
}

public sealed class AssistantOptionsValidator : IValidateOptions<AssistantOptions>
{
    public ValidateOptionsResult Validate(string? name, AssistantOptions options) =>
        options.FileHosts?.All(host => Uri.CheckHostName(host) == UriHostNameType.Dns) != false ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Assistants:FileHosts lists host names, such as files.example.com, without https:// or a path.");
}

/// <summary>A file of the chat, as ChatGPT hands it to a tool. It fills this in itself, and needs all four names and no others.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChatFile(
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    [property: JsonPropertyName("file_id")] string FileId,
    [property: JsonPropertyName("mime_type")] string? MimeType = null,
    [property: JsonPropertyName("file_name")] string? FileName = null);

public sealed class ChatFiles(OutboundHttp outbound, IOptions<AssistantOptions> options, ILogger<ChatFiles> logger)
{
    /// <summary>Kept in memory while it is passed on. Larger files take the upload link.</summary>
    private const int MaxBytes = 32 * 1024 * 1024;

    /// <summary>Null when the file can't be fetched. Its address is a secret of the chat, so only the host is logged.</summary>
    public async Task<byte[]?> FetchAsync(ChatFile file, CancellationToken ct)
    {
        var host = Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var url) ? url.IdnHost : null;
        try
        {
            if (url is null || !options.Value.Lists(url)) throw new OutboundException("Assistants:FileHosts doesn't list this host.");
            var response = await outbound.SendAsync(new OutboundRequest(file.DownloadUrl)
            {
                MaxBytes = MaxBytes, Timeout = TimeSpan.FromSeconds(30), MayVisit = options.Value.Lists
            }, ct);
            if (response.IsSuccess) return response.Body;
            throw new OutboundException($"It answered {(int)response.Status}.");
        }
        catch (OutboundException error)
        {
            logger.LogWarning("A chat's file at {Host} wasn't fetched: {Reason}", host, error.Message);
            return null;
        }
    }
}
