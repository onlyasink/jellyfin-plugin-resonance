using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Resonance.YouTubeMusic;

/// <summary>Helpers for navigating InnerTube JSON without brittle fixed paths.</summary>
internal static class YtJson
{
    /// <summary>Navigates a path of property names / array indices. Returns null if any step is missing.</summary>
    public static JsonElement? Nav(this JsonElement el, params object[] path)
    {
        var cur = el;
        foreach (var p in path)
        {
            switch (p)
            {
                case string name:
                    if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(name, out var next))
                    {
                        return null;
                    }

                    cur = next;
                    break;
                case int idx:
                    if (cur.ValueKind != JsonValueKind.Array)
                    {
                        return null;
                    }

                    var len = cur.GetArrayLength();
                    if (idx < 0)
                    {
                        idx = len + idx;
                    }

                    if (idx < 0 || idx >= len)
                    {
                        return null;
                    }

                    cur = cur[idx];
                    break;
                default:
                    return null;
            }
        }

        return cur;
    }

    /// <summary>Navigates and returns a string value.</summary>
    public static string? Str(this JsonElement el, params object[] path)
    {
        var v = el.Nav(path);
        if (v is null)
        {
            return null;
        }

        return v.Value.ValueKind switch
        {
            JsonValueKind.String => v.Value.GetString(),
            JsonValueKind.Number => v.Value.GetRawText(),
            _ => null,
        };
    }

    /// <summary>Returns the property if it exists.</summary>
    public static JsonElement? Prop(this JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) ? v : null;

    /// <summary>Enumerates array items or nothing.</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement? el)
    {
        if (el is { ValueKind: JsonValueKind.Array } arr)
        {
            foreach (var i in arr.EnumerateArray())
            {
                yield return i;
            }
        }
    }

    /// <summary>Enumerates array items or nothing.</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement el) => ((JsonElement?)el).Items();

    /// <summary>Concatenates the text of a "runs" / "simpleText" text object.</summary>
    public static string? Text(this JsonElement? textObj)
    {
        if (textObj is not { } t || t.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (t.TryGetProperty("simpleText", out var st))
        {
            return st.GetString();
        }

        if (t.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var r in runs.EnumerateArray())
            {
                sb.Append(r.Str("text"));
            }

            return sb.ToString();
        }

        if (t.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
        {
            return c.GetString();
        }

        return null;
    }

    /// <summary>Gets the run list of a text object.</summary>
    public static List<JsonElement> Runs(this JsonElement? textObj)
        => textObj?.Prop("runs").Items().ToList() ?? new List<JsonElement>();

    /// <summary>Depth-first search for every value stored under <paramref name="key"/>.</summary>
    public static IEnumerable<JsonElement> FindAll(this JsonElement el, string key, int maxDepth = 64)
    {
        var stack = new Stack<(JsonElement El, int Depth)>();
        stack.Push((el, 0));
        var results = new List<JsonElement>();
        while (stack.Count > 0)
        {
            var (cur, depth) = stack.Pop();
            if (depth > maxDepth)
            {
                continue;
            }

            if (cur.ValueKind == JsonValueKind.Object)
            {
                var children = new List<JsonElement>();
                foreach (var prop in cur.EnumerateObject())
                {
                    if (prop.NameEquals(key))
                    {
                        results.Add(prop.Value);
                    }

                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        children.Add(prop.Value);
                    }
                }

                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], depth + 1));
                }
            }
            else if (cur.ValueKind == JsonValueKind.Array)
            {
                var arr = cur.EnumerateArray().ToList();
                for (var i = arr.Count - 1; i >= 0; i--)
                {
                    stack.Push((arr[i], depth + 1));
                }
            }
        }

        return results;
    }

    /// <summary>Finds the first value under <paramref name="key"/> (depth-first, document order).</summary>
    public static JsonElement? FindFirst(this JsonElement el, string key)
    {
        foreach (var v in el.FindAll(key))
        {
            return v;
        }

        return null;
    }

    /// <summary>Returns the largest thumbnail URL found in a thumbnail container.</summary>
    public static string? BestThumbnail(this JsonElement? container)
    {
        if (container is not { } c)
        {
            return null;
        }

        JsonElement? list = null;
        foreach (var t in c.FindAll("thumbnails", 6))
        {
            if (t.ValueKind == JsonValueKind.Array && t.GetArrayLength() > 0)
            {
                list = t;
                break;
            }
        }

        if (list is null)
        {
            return null;
        }

        string? best = null;
        var bestW = -1;
        foreach (var th in list.Value.EnumerateArray())
        {
            var w = th.Nav("width") is { ValueKind: JsonValueKind.Number } wn ? wn.GetInt32() : 0;
            if (w >= bestW)
            {
                bestW = w;
                best = th.Str("url");
            }
        }

        return UpscaleThumbnail(best);
    }

    /// <summary>Rewrites googleusercontent thumbnail size suffixes to a larger square size.</summary>
    public static string? UpscaleThumbnail(string? url, int size = 544)
    {
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = "https:" + url;
        }

        if (url.Contains("googleusercontent.com", StringComparison.Ordinal) || url.Contains("ggpht.com", StringComparison.Ordinal))
        {
            var idx = url.LastIndexOf('=');
            if (idx > url.LastIndexOf('/'))
            {
                return url[..idx] + "=w" + size + "-h" + size + "-l90-rj";
            }
        }

        return url;
    }

    /// <summary>Parses "3:45" / "1:02:03" into seconds.</summary>
    public static int? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3)
        {
            return null;
        }

        var total = 0;
        foreach (var p in parts)
        {
            if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return null;
            }

            total = (total * 60) + n;
        }

        return total;
    }

    /// <summary>Returns true for "3:45" style strings.</summary>
    public static bool IsDuration(string? text)
        => text is not null && System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^(\d+:)*\d+:\d{2}$");
}
