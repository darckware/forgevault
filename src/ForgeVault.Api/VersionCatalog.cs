using System.Text.RegularExpressions;

namespace ForgeVault.Api;

public sealed record ChangelogSectionDto(string Title, IReadOnlyList<string> Items);
public sealed record ChangelogReleaseDto(string Version, string? Date, IReadOnlyList<ChangelogSectionDto> Sections);
public sealed record SystemComponentDto(string Id, string Name, string Version, string Detail, string Status);

public static partial class VersionCatalog
{
    public const string GithubRepoUrl = "https://github.com/darckware/forgevault";

    [GeneratedRegex(@"^##\s+\[?v?([0-9]+\.[0-9]+\.[0-9]+[^\]]*)\]?(?:\s*-\s*([0-9]{4}-[0-9]{2}-[0-9]{2}))?\s*$")]
    private static partial Regex ReleaseHeaderRegex();

    [GeneratedRegex(@"^###\s+(.+?)\s*$")]
    private static partial Regex SectionHeaderRegex();

    public static string ResolveAppVersion()
    {
        var env = Environment.GetEnvironmentVariable("FORGEVAULT_VERSION")?.Trim();
        if (!string.IsNullOrEmpty(env) && !string.Equals(env, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return env;
        }

        var path = FindRepoFile("VERSION");
        if (path is not null)
        {
            var text = File.ReadAllText(path).Trim();
            if (!string.IsNullOrEmpty(text))
            {
                return text;
            }
        }

        return "unknown";
    }

    public static IReadOnlyList<ChangelogReleaseDto> ParseChangelog(int limit = 20)
    {
        var path = FindRepoFile("CHANGELOG.md");
        if (path is null)
        {
            return [];
        }

        var releases = new List<ChangelogReleaseDto>();
        string? currentVersion = null;
        string? currentDate = null;
        List<(string Title, List<string> Items)>? currentSections = null;

        void FlushCurrent()
        {
            if (currentVersion is not null && currentSections is not null)
            {
                releases.Add(new ChangelogReleaseDto(
                    currentVersion,
                    currentDate,
                    currentSections.Select(s => new ChangelogSectionDto(s.Title, s.Items)).ToList()));
            }
        }

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            var relMatch = ReleaseHeaderRegex().Match(line);
            if (relMatch.Success)
            {
                FlushCurrent();
                if (releases.Count >= limit)
                {
                    currentVersion = null;
                    break;
                }

                currentVersion = relMatch.Groups[1].Value.Trim();
                currentDate = relMatch.Groups[2].Success ? relMatch.Groups[2].Value.Trim() : null;
                currentSections = [];
                continue;
            }

            if (currentSections is null)
            {
                continue;
            }

            var secMatch = SectionHeaderRegex().Match(line);
            if (secMatch.Success)
            {
                currentSections.Add((secMatch.Groups[1].Value.Trim(), []));
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                var item = line[2..].Trim();
                if (string.IsNullOrEmpty(item))
                {
                    continue;
                }

                if (currentSections.Count == 0)
                {
                    currentSections.Add(("Alterações", []));
                }

                currentSections[^1].Items.Add(item);
            }
        }

        if (releases.Count < limit)
        {
            FlushCurrent();
        }

        return releases;
    }

    private static string? FindRepoFile(string fileName)
    {
        var roots = new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
        foreach (var start in roots)
        {
            var dir = new DirectoryInfo(start);
            for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
