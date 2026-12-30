using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.MediaJobs;

internal sealed class MediaLimit
{
    public int Requests { get; init; }
    public int Concurrent { get; init; }
    public long CostMicros { get; init; }

    public bool Allows(long maximum) => Requests > 0 && Concurrent > 0 && CostMicros >= maximum;
}

internal class MediaActionOptions
{
    public bool Enabled { get; init; }
    public string? Model { get; init; }
    public string? Disclosure { get; init; }
    public long MaxCostMicros { get; init; }
}

internal sealed class VoiceOptions : MediaActionOptions
{
    public string[] Voices { get; init; } = [];
    public string[] Languages { get; init; } = [];

    public bool Approved => Voices is { Length: > 0 and <= 64 } && Languages is { Length: > 0 and <= 64 } &&
        Voices.All(id => id != null && Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")) &&
        Languages.All(id => id is { Length: <= 35 } && Regex.IsMatch(id, @"\A[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*\z"));
}

/// <summary>One operator gateway and budget. The original top-level price, model and terms cover images only.</summary>
internal sealed class MediaJobOptions : MediaActionOptions
{
    public string? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public string[] Workspaces { get; init; } = [];
    public MediaLimit Installation { get; init; } = new();
    public MediaLimit Workspace { get; init; } = new();
    public MediaLimit Person { get; init; } = new();
    public MediaActionOptions Audio { get; init; } = new();
    public VoiceOptions Voice { get; init; } = new();

    public bool Configured => Enabled && Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "" &&
        !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Any(char.IsControl) &&
        (Priced(this) || Priced(Audio) || Priced(Voice) && Voice.Approved);

    private bool Priced(MediaActionOptions action) => action.Enabled && action.MaxCostMicros is > 0 and <= 9007199254740991 &&
        Installation.Allows(action.MaxCostMicros) && Workspace.Allows(action.MaxCostMicros) && Person.Allows(action.MaxCostMicros) &&
        !string.IsNullOrWhiteSpace(action.Model) && action.Model.Length <= 200 && !action.Model.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(action.Disclosure);

    // Changes to the recipient, terms, model, price or approved voice catalog require new consent.
    public MediaOffers Offers(string kind, ProviderBudget budget)
    {
        if (kind != PublicationKinds.Game || !Configured) return MediaOffers.Off;
        var image = Priced(this) && budget.Allows(MaxCostMicros) ? new MediaOffer(true, Model, Disclosure,
            Hash(new { Endpoint, Model, Disclosure, MaxCostMicros }), MaxCostMicros) : MediaOffer.Off;
        var audio = Priced(Audio) && budget.Allows(Audio.MaxCostMicros)
            ? new MediaOffer(true, Audio.Model, Audio.Disclosure, Hash(new { Endpoint, Audio }), Audio.MaxCostMicros)
            : MediaOffer.Off;
        var voice = Priced(Voice) && Voice.Approved && budget.Allows(Voice.MaxCostMicros)
            ? new MediaOffer(true, Voice.Model, Voice.Disclosure, Hash(new { Endpoint, Voice }), Voice.MaxCostMicros,
                Voice.Voices, Voice.Languages) : MediaOffer.Off;
        return new(image, audio, voice);
    }

    private static string Hash(object disclosure) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(disclosure)));
}

internal sealed record MediaOffer(bool Enabled, string? Model, string? Disclosure, string? Notice, long MaxCostMicros,
    string[]? Voices = null, string[]? Languages = null)
{
    public static readonly MediaOffer Off = new(false, null, null, null, 0);
}

internal sealed record MediaOffers(MediaOffer Capability, MediaOffer Audio, MediaOffer Voice)
{
    public static readonly MediaOffers Off = new(MediaOffer.Off, MediaOffer.Off, MediaOffer.Off);

    public MediaOffer For(string operation) => operation switch
    {
        "image" or "edit" => Capability,
        "audio" => Audio,
        "voice" => Voice,
        _ => MediaOffer.Off
    };
}
