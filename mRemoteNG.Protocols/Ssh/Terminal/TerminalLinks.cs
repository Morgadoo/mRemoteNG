using System.Text.RegularExpressions;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>Finds web addresses in terminal text and decides which links may be opened.</summary>
internal static partial class TerminalLinks
{
    /// <summary>The address around <paramref name="index"/> in a line of text, or null.</summary>
    public static (int Start, int Length, string Uri)? FindAt(string text, int index)
    {
        foreach (Match match in UrlPattern().Matches(text))
        {
            var url = TrimEnd(match.Value);
            if (index >= match.Index && index < match.Index + url.Length)
                return IsOpenable(url) ? (match.Index, url.Length, url) : null;
        }
        return null;
    }

    /// <summary>
    /// Only addresses a browser or mail client handles: the text comes from the remote machine, which must not be
    /// able to start other programs through a custom scheme or open local files.
    /// </summary>
    public static bool IsOpenable(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https" or "ftp" or "mailto";

    /// <summary>Drops punctuation that ends the sentence, and a closing bracket that was opened before the address.</summary>
    private static string TrimEnd(string url)
    {
        while (url.Length > 0)
        {
            char last = url[^1];
            bool unbalanced = last switch
            {
                ')' => url.Count(c => c == ')') > url.Count(c => c == '('),
                ']' => url.Count(c => c == ']') > url.Count(c => c == '['),
                _ => last is '.' or ',' or ';' or ':' or '!' or '?' or '\'',
            };
            if (!unbalanced)
                break;
            url = url[..^1];
        }
        return url;
    }

    [GeneratedRegex("""(?:https?|ftp)://[^\s"<>`{}|\\^]+|mailto:[^\s"<>`{}|\\^]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();
}
