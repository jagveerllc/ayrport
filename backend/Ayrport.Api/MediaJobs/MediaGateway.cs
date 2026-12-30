using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ayrport.Api.MediaJobs;

/// <summary>The complete disclosure to the gateway. No title, workspace, user, source IDs or draft.</summary>
internal sealed record MediaOrder(Guid Id, string Operation, string Model, long MaxCostMicros, string Prompt,
    byte[]? Image, byte[]? Mask,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Voice = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Language = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Pace = null);

internal sealed record MediaReceipt(Guid Id, string Model, bool Safe, long CostMicros, byte[]? Image = null,
    byte[]? Audio = null, bool Licensed = false, string? Voice = null);

internal interface IMediaGateway
{
    Task<MediaReceipt> SendAsync(MediaOrder order, CancellationToken ct);
}

internal sealed class MediaGateway(HttpClient client, MediaJobOptions options) : IMediaGateway
{
    private static readonly JsonSerializerOptions Clip = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2
    };

    public async Task<MediaReceipt> SendAsync(MediaOrder order, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            Content = JsonContent.Create(order, options: order.Operation is "voice" or "audio" ? Clip : JsonSerializerOptions.Web)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            return new(order.Id, order.Model, false, 0, null);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException();

        // Never read provider error text, redirects, arbitrary result locations, or an unbounded body.
        await response.Content.LoadIntoBufferAsync(6 * 1024 * 1024, ct);
        return await response.Content.ReadFromJsonAsync<MediaReceipt>(Strict, ct) ?? throw new InvalidDataException();
    }
}
