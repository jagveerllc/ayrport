using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ayrport.Application.Publishing;

/// <summary>Who a work is for, as its maker says in the file, and what to know before opening it.</summary>
public sealed record ContentRating(string Audience, IReadOnlyList<string> Notes)
{
    public const string ForEveryone = "everyone";
    public const string ForAdults = "mature";
    public const string NotSaid = "unknown";

    /// <summary>What a title has until its first version says something.</summary>
    public static ContentRating Unknown { get; } = new(NotSaid, []);

    [JsonIgnore]
    public bool IsMature => Audience == ForAdults;

    /// <summary>
    /// What someone agrees to before they open a mature title: these notes, and no later ones. Null for a title that anyone
    /// may just open. Checked at every step up to the title's files.
    /// </summary>
    public string? NoticeVersion() => IsMature
        ? Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Notes)))
        : null;
}
