namespace Ayrport.Application.Publishing;

/// <summary>
/// A publisher's own page for tips or a shop, which the page of their title links to with its host name. Ayrport never
/// opens the address, and a report of the title includes it.
/// </summary>
public static class SupportLink
{
    public const int MaxLength = 500;

    /// <summary>
    /// The address as it is stored: a full https one with a public host name in ASCII, so that a look-alike in another
    /// alphabet shows as one. Empty for none; null for one that can't be used.
    /// </summary>
    public static string? Read(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) ||
            url is not { Scheme: "https", HostNameType: UriHostNameType.Dns, IsDefaultPort: true, UserInfo: "" } ||
            !url.IdnHost.Contains('.')) return null;
        var address = new UriBuilder(url) { Host = url.IdnHost }.Uri.AbsoluteUri;
        return address.Length <= MaxLength ? address : null;
    }
}
