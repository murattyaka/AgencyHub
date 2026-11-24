using System.Xml;

namespace AgencyHub.Modules.Seo.Application;

/// <summary>
/// Minimal robots.txt (RFC 9309) reader: picks the group for our product token, falling back to "*",
/// and applies the longest matching Allow/Disallow rule ("*" and "$" wildcards supported).
/// </summary>
internal sealed class RobotsTxt
{
    public const string ProductToken = "agencyhub";

    private readonly List<(string Pattern, bool Allow)> _rules;

    private RobotsTxt(List<(string Pattern, bool Allow)> rules, IReadOnlyList<string> sitemaps)
    {
        _rules = rules;
        Sitemaps = sitemaps;
    }

    public static RobotsTxt Empty { get; } = new([], []);

    public IReadOnlyList<string> Sitemaps { get; }

    public static RobotsTxt Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var sitemaps = new List<string>();
        var groups = new List<(List<string> Agents, List<(string, bool)> Rules)>();
        (List<string> Agents, List<(string, bool)> Rules)? current = null;
        var lastWasAgent = false;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Split('#', 2)[0].Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();

            if (key.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (current is null || !lastWasAgent)
                {
                    current = ([], []);
                    groups.Add(current.Value);
                }

                current.Value.Agents.Add(value);
                lastWasAgent = true;
                continue;
            }

            lastWasAgent = false;
            if (key.Equals("sitemap", StringComparison.OrdinalIgnoreCase))
            {
                sitemaps.Add(value);
            }
            else if (current is not null && value.Length > 0
                && (key.Equals("allow", StringComparison.OrdinalIgnoreCase) || key.Equals("disallow", StringComparison.OrdinalIgnoreCase)))
            {
                current.Value.Rules.Add((value, key.Equals("allow", StringComparison.OrdinalIgnoreCase)));
            }
        }

        var group = groups.FirstOrDefault(g => g.Agents.Any(a => a.Equals(ProductToken, StringComparison.OrdinalIgnoreCase)));
        if (group.Agents is null)
        {
            group = groups.FirstOrDefault(g => g.Agents.Contains("*"));
        }

        return new RobotsTxt(group.Rules ?? [], sitemaps);
    }

    public bool IsAllowed(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var path = uri.PathAndQuery;
        var best = (Length: -1, Allow: true);
        foreach (var (pattern, allow) in _rules)
        {
            if (Matches(pattern, path) && (pattern.Length > best.Length || (pattern.Length == best.Length && allow)))
            {
                best = (pattern.Length, allow);
            }
        }

        return best.Allow;
    }

    internal static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        if (!path.StartsWith(parts[0], StringComparison.Ordinal))
        {
            return false;
        }

        var position = parts[0].Length;
        for (var i = 1; i < parts.Length; i++)
        {
            var index = path.IndexOf(parts[i], position, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            position = index + parts[i].Length;
        }

        return !anchored || position == path.Length || (parts.Length > 1 && path.EndsWith(parts[^1], StringComparison.Ordinal));
    }
}

internal sealed record SitemapDocument(bool IsIndex, IReadOnlyList<string> Locations);

/// <summary>
/// XML sitemap reader hardened against XXE and entity expansion: DTDs are prohibited, no resolver is used
/// and the document size is capped by the caller (bounded download).
/// </summary>
internal static class SitemapReader
{
    public static SitemapDocument? TryRead(byte[] xml, int maxLocations)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
        };

        try
        {
            using var stream = new MemoryStream(xml, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            bool? isIndex = null;
            var locations = new List<string>();

            while (reader.Read() && locations.Count < maxLocations)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (isIndex is null)
                {
                    if (reader.LocalName is not ("urlset" or "sitemapindex"))
                    {
                        return null;
                    }

                    isIndex = reader.LocalName == "sitemapindex";
                }
                else if (reader.LocalName == "loc")
                {
                    var value = reader.ReadElementContentAsString().Trim();
                    if (value.Length > 0)
                    {
                        locations.Add(value);
                    }
                }
            }

            return isIndex is null ? null : new SitemapDocument(isIndex.Value, locations);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
