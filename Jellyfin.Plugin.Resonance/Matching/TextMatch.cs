using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Resonance.Matching;

/// <summary>String normalisation and similarity helpers used when matching tracks across services.</summary>
public static partial class TextMatch
{
    private static readonly string[] VersionKeywords =
    {
        "live", "remix", "acoustic", "instrumental", "karaoke", "cover", "demo", "edit", "mix", "version",
        "remaster", "remastered", "slowed", "sped up", "reverb", "nightcore", "8d", "extended", "radio edit", "mono", "unplugged",
    };

    private static readonly string[] SuspectKeywords = { "karaoke", "cover", "nightcore", "slowed", "sped up", "8d audio", "reverb", "tribute", "lyrics video", "instrumental" };

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\s+(feat\.?|ft\.?|featuring)\s+.*$", RegexOptions.IgnoreCase)]
    private static partial Regex FeatRegex();

    [GeneratedRegex(@"\s+-\s+(.*?(remaster|live|version|edit|mix|mono|stereo|acoustic|demo|single).*)$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffixRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlnumRegex();

    [GeneratedRegex(@"\s*(,|&|\band\b|\bx\b|\bfeat\.?|\bft\.?|\bfeaturing\b|\bwith\b|;|/|\+)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSplitRegex();

    /// <summary>Lower-cases, strips diacritics and punctuation.</summary>
    /// <param name="s">Input.</param>
    /// <returns>Normalised string.</returns>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var formD = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        var r = sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        r = r.Replace("&", " and ", StringComparison.Ordinal).Replace("’", "'", StringComparison.Ordinal);
        r = r.Replace("'", string.Empty, StringComparison.Ordinal);
        r = NonAlnumRegex().Replace(r, " ").Trim();
        if (r.StartsWith("the ", StringComparison.Ordinal))
        {
            r = r[4..];
        }

        return r;
    }

    /// <summary>Normalises a title and removes bracketed/featuring/remaster decorations.</summary>
    /// <param name="title">Title.</param>
    /// <returns>Core title.</returns>
    public static string CoreTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var t = BracketRegex().Replace(title, string.Empty);
        t = FeatRegex().Replace(t, string.Empty);
        t = DashSuffixRegex().Replace(t, string.Empty);
        var n = Normalize(t);
        return n.Length == 0 ? Normalize(title) : n;
    }

    /// <summary>Splits an artist string ("A, B & C feat. D") into normalised artist names.</summary>
    /// <param name="artists">Artist string.</param>
    /// <returns>Names.</returns>
    public static List<string> SplitArtists(string? artists)
    {
        if (string.IsNullOrWhiteSpace(artists))
        {
            return new List<string>();
        }

        return ArtistSplitRegex().Split(artists)
            .Select(Normalize)
            .Where(a => a.Length > 0 && a is not ("feat" or "ft" or "featuring" or "with" or "and" or "x"))
            .Distinct()
            .ToList();
    }

    /// <summary>Returns the version keywords present in a title (live, remix ...).</summary>
    /// <param name="title">Title.</param>
    /// <returns>Keywords.</returns>
    public static HashSet<string> VersionTags(string? title)
    {
        var n = " " + Normalize(title) + " ";
        return VersionKeywords.Where(k => n.Contains(" " + k + " ", StringComparison.Ordinal)).ToHashSet();
    }

    /// <summary>Returns true when the candidate looks like a karaoke/cover/fan edit the source does not mention.</summary>
    /// <param name="source">Source title.</param>
    /// <param name="candidate">Candidate title.</param>
    /// <returns>True when suspicious.</returns>
    public static bool IsSuspectVersion(string source, string candidate)
    {
        var s = Normalize(source);
        var c = Normalize(candidate);
        return SuspectKeywords.Any(k => c.Contains(k, StringComparison.Ordinal) && !s.Contains(k, StringComparison.Ordinal));
    }

    /// <summary>Similarity between 0 and 1 combining token overlap and edit distance.</summary>
    /// <param name="a">First (normalised) string.</param>
    /// <param name="b">Second (normalised) string.</param>
    /// <returns>Similarity.</returns>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        if (a == b)
        {
            return 1;
        }

        var ta = a.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var tb = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var inter = ta.Intersect(tb).Count();
        var jaccard = (double)inter / ta.Union(tb).Count();
        var containment = (double)inter / Math.Min(ta.Count, tb.Count);
        var lev = 1.0 - ((double)Levenshtein(a, b) / Math.Max(a.Length, b.Length));
        return Math.Max(lev, (jaccard * 0.5) + (containment * 0.5 * (Math.Min(ta.Count, tb.Count) >= 2 ? 1 : 0.8)));
    }

    /// <summary>Best similarity between any artist pairs.</summary>
    /// <param name="a">Artists A.</param>
    /// <param name="b">Artists B.</param>
    /// <returns>Similarity 0..1.</returns>
    public static double ArtistSimilarity(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0.5;
        }

        var best = 0.0;
        foreach (var x in a)
        {
            foreach (var y in b)
            {
                best = Math.Max(best, Similarity(x, y));
            }
        }

        // a joined comparison catches "Simon & Garfunkel" vs ["Simon", "Garfunkel"]
        best = Math.Max(best, Similarity(string.Join(' ', a), string.Join(' ', b)));
        return best;
    }

    /// <summary>Levenshtein distance.</summary>
    /// <param name="a">A.</param>
    /// <param name="b">B.</param>
    /// <returns>Distance.</returns>
    public static int Levenshtein(string a, string b)
    {
        if (a.Length > 200 || b.Length > 200)
        {
            a = a.Length > 200 ? a[..200] : a;
            b = b.Length > 200 ? b[..200] : b;
        }

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        return prev[b.Length];
    }

    /// <summary>Builds a matching key "artist|title".</summary>
    /// <param name="artist">Primary artist.</param>
    /// <param name="title">Title.</param>
    /// <returns>Key.</returns>
    public static string Key(string? artist, string? title)
        => (SplitArtists(artist).FirstOrDefault() ?? string.Empty) + "|" + CoreTitle(title);

    /// <summary>Creates a filesystem-safe name.</summary>
    /// <param name="name">Name.</param>
    /// <param name="fallback">Fallback when empty.</param>
    /// <returns>Safe name.</returns>
    public static string SafeFileName(string? name, string fallback = "Unknown")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        var r = sb.ToString().Trim().TrimEnd('.').Trim();
        if (r.Length > 120)
        {
            r = r[..120].Trim();
        }

        return r.Length == 0 || r == "." || r == ".." ? fallback : r;
    }
}
