using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FinFold.Merging;

/// <summary>Season and episode numbers read from a file name, for example S06E21E22 or 6x24-25.</summary>
public sealed record EpisodeNumbers(int Season, int Start, int End);

/// <summary>A movie title (and year, if any) read from a file name, for example "The Godfather Part II (1974)".</summary>
public sealed record MovieFileTitle(string Title, int? Year);

/// <summary>
/// Reads what a file name says about an item. Jellyfin metadata can be wrong (a file identified as another movie,
/// or two episodes given the same episode record), so FinFold checks the file names before it merges: two files
/// whose names clearly point at different episodes or movies are never merged.
/// </summary>
public static partial class FileNameSignals
{
    /// <summary>Reads season and episode numbers (with a range for multi-episode files) from a path.</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The numbers, or null when the file name has none.</returns>
    public static EpisodeNumbers? ParseEpisode(string? path)
    {
        var name = FileName(path);
        if (name.Length == 0)
        {
            return null;
        }

        var m = SxxEyy().Match(name);
        if (m.Success)
        {
            var season = Int(m.Groups["s"].Value);
            var numbers = m.Groups["e"].Captures.Select(c => Int(c.Value)).ToList();
            return new EpisodeNumbers(season, numbers.Min(), numbers.Max());
        }

        m = NxNN().Match(name);
        if (m.Success)
        {
            var start = Int(m.Groups["e"].Value);
            var end = m.Groups["end"].Success ? Int(m.Groups["end"].Value) : start;
            return new EpisodeNumbers(Int(m.Groups["s"].Value), Math.Min(start, end), Math.Max(start, end));
        }

        return null;
    }

    /// <summary>
    /// Reads a movie title and year from a file name. The title stops at the year or at the first release tag
    /// (1080p, BluRay, x264, ...), so "Heat.1995.1080p.BluRay.mkv" and "Heat (1995) - Director's Cut.mkv" both read as "heat".
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <returns>The title, or null when nothing usable is left.</returns>
    public static MovieFileTitle? ParseMovie(string? path)
    {
        // Jellyfin's own naming for versions in one folder: "Heat (1995)/Heat (1995) - Director's Cut.mkv".
        var name = FileName(path);
        var folder = FolderName(path);
        if (folder.Length > 0 && name.StartsWith(folder + " - ", StringComparison.OrdinalIgnoreCase))
        {
            name = folder;
        }

        return ParseTitle(name);
    }

    /// <summary>Reads a movie title and year from the name of the folder a file is in, for example "Heat (1995)".</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The title, or null when there is no folder name.</returns>
    public static MovieFileTitle? ParseMovieFolder(string? path)
    {
        return ParseTitle(FolderName(path));
    }

    private static MovieFileTitle? ParseTitle(string name)
    {
        if (name.Length == 0)
        {
            return null;
        }

        name = name.Replace('.', ' ').Replace('_', ' ');
        int? year = null;
        var cut = name.Length;

        // The first year that is not at the very start (so "2001 A Space Odyssey" keeps its title).
        foreach (Match y in Year().Matches(name))
        {
            if (y.Index > 0)
            {
                year = Int(y.Groups["y"].Value);
                cut = y.Index;
                break;
            }
        }

        var tag = ReleaseTag().Match(name);
        if (tag.Success && tag.Index > 0 && tag.Index < cut)
        {
            cut = tag.Index;
        }

        var title = StripArticle(DuplicateFinder.NormalizeTitle(name[..cut]));
        return title.Length == 0 ? null : new MovieFileTitle(title, year);
    }

    /// <summary>
    /// Says whether the file names of two items point at different things. Unknown or missing names never disagree.
    /// </summary>
    /// <param name="a">The first item.</param>
    /// <param name="b">The second item.</param>
    /// <returns>A short reason when they disagree, otherwise null.</returns>
    public static string? Disagreement(MediaCandidate a, MediaCandidate b)
    {
        if (a.Kind != b.Kind)
        {
            return "different kinds";
        }

        if (a.Kind == CandidateKind.Episode)
        {
            var x = ParseEpisode(a.Path);
            var y = ParseEpisode(b.Path);
            return x is not null && y is not null && x != y
                ? "file names say different episodes (" + Describe(x) + " vs " + Describe(y) + ")"
                : null;
        }

        var fileA = ParseMovie(a.Path);
        var fileB = ParseMovie(b.Path);
        var folderA = ParseMovieFolder(a.Path);
        var folderB = ParseMovieFolder(b.Path);

        var yearA = fileA?.Year ?? folderA?.Year;
        var yearB = fileB?.Year ?? folderB?.Year;
        if (yearA.HasValue && yearB.HasValue && yearA != yearB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"file names say different years ({yearA} vs {yearB})");
        }

        if (fileA is null || fileB is null || string.Equals(fileA.Title, fileB.Title, StringComparison.Ordinal))
        {
            return null;
        }

        // The file names differ. That is fine when each file sits in its own movie folder and the folders agree
        // (for example "Heat (1995)/movie.mkv"), but not when the files share a folder or the folders differ too.
        var sameFolder = string.Equals(FolderPath(a.Path), FolderPath(b.Path), StringComparison.OrdinalIgnoreCase);
        if (!sameFolder && folderA is not null && folderB is not null
            && string.Equals(folderA.Title, folderB.Title, StringComparison.Ordinal))
        {
            return null;
        }

        return "file names say different movies (\"" + fileA.Title + "\" vs \"" + fileB.Title + "\")";
    }

    private static string Describe(EpisodeNumbers n) => n.Start == n.End
        ? string.Create(CultureInfo.InvariantCulture, $"S{n.Season:00}E{n.Start:00}")
        : string.Create(CultureInfo.InvariantCulture, $"S{n.Season:00}E{n.Start:00}-E{n.End:00}");

    private static string FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        // Paths can come from Windows or Linux servers; take whatever follows the last separator.
        var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return Path.GetFileNameWithoutExtension(path[(slash + 1)..]).Trim();
    }

    private static string FolderPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return slash > 0 ? path[..slash] : string.Empty;
    }

    private static string FolderName(string? path)
    {
        var folder = FolderPath(path);
        var slash = Math.Max(folder.LastIndexOf('/'), folder.LastIndexOf('\\'));
        return folder[(slash + 1)..].Trim();
    }

    private static string StripArticle(string title)
    {
        foreach (var article in new[] { "the ", "a ", "an " })
        {
            if (title.StartsWith(article, StringComparison.Ordinal) && title.Length > article.Length)
            {
                return title[article.Length..];
            }
        }

        return title;
    }

    private static int Int(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(?<![a-z0-9])s(?<s>\d{1,3})[ ._-]?e(?<e>\d{1,4})(?![0-9])(?:[ ._-]*(?:e|-)(?<e>\d{1,4})(?![0-9a-z]))*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SxxEyy();

    [GeneratedRegex(@"(?<![a-z0-9])(?<s>\d{1,2})x(?<e>\d{2,3})(?![0-9])(?:-(?:\d{1,2}x)?(?<end>\d{2,3})(?![0-9a-z]))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NxNN();

    [GeneratedRegex(@"[\(\[ ](?<y>(?:19|20)\d{2})(?:[\)\] ]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Year();

    [GeneratedRegex(@"(?<![a-z0-9])(?:480p|576p|720p|1080p|1080i|2160p|4k|uhd|bluray|blu ray|bdrip|brrip|remux|web dl|web-dl|webrip|hdtv|dvdrip|dvd|x264|x265|h264|h265|hevc|xvid|hdr|hdr10|proper|repack)(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTag();
}
