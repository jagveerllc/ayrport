using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Common;

namespace Ayrport.Application.Publishing;

/// <summary>
/// Who a game or story is for, as its publisher says, and what to know before opening it. A title has a current and a live
/// one, like its description. A poem, picture or track has its notes in its edition and is always for everyone.
/// </summary>
public sealed record ContentRating(string Suitability, string Notes)
{
    public const string General = "general";
    public const string Mature = "mature";
    public const int MaxNotes = 500;

    /// <summary>What a title has until its publisher says otherwise.</summary>
    public static ContentRating Everyone => new(General, "");

    public bool IsMature => Suitability == Mature;

    /// <summary>A title with mature themes has to say what they are.</summary>
    public bool IsValid() =>
        Suitability is General or Mature && PlainText.Fits(Notes, MaxNotes, required: IsMature);

    /// <summary>
    /// What someone agrees to before they open a title with mature themes: these notes, and no later ones. Null for a title
    /// that anyone may just open. Checked at every step up to the title's files.
    /// </summary>
    public string? NoticeVersion() => IsMature
        ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Notes)))
        : null;
}
