namespace Ayrport.Application.Common;

/// <summary>Text a publisher writes: up to a length, with line breaks and tabs but no other control characters.</summary>
public static class PlainText
{
    public static bool Fits(string? text, int limit, bool required = false) =>
        text is not null && text.Length <= limit && (!required || !string.IsNullOrWhiteSpace(text)) &&
        !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
}
