using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FinFold.Merging;

/// <summary>Options that change how duplicates are matched.</summary>
public sealed record MatchOptions
{
    public bool MatchOnTitleWhenNoProviderIds { get; init; }

    public bool OnlyWithinSameLibrary { get; init; } = true;
}

/// <summary>A set of items that are the same title and should become one item with several versions.</summary>
/// <param name="Items">The items.</param>
/// <param name="Reason">For a conflict, why it was held back; otherwise null.</param>
public sealed record DuplicateGroup(IReadOnlyList<MediaCandidate> Items, string? Reason = null);

/// <summary>The result of a duplicate search.</summary>
public sealed record DuplicateSearchResult(IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<DuplicateGroup> Conflicts);

/// <summary>
/// Finds duplicates. Items are linked when they share any match key (for example the same Tmdb id),
/// and linked items form one group. Episodes with season and episode numbers match only on
/// series + season + episode (range), never on episode provider ids, because Jellyfin can give two
/// different episodes the same episode record. A group is held back as a conflict when two of its items
/// carry different ids from the same provider, or when their file names point at different
/// episodes or movies, because that usually means one of them is mis-identified.
/// </summary>
public static class DuplicateFinder
{
    /// <summary>Provider ids that identify a movie or an episode. Compared case-insensitively.</summary>
    public static readonly IReadOnlyList<string> IdentityProviders = new[] { "Tmdb", "Imdb", "Tvdb" };

    public static DuplicateSearchResult Find(IEnumerable<MediaCandidate> candidates, MatchOptions options)
    {
        var items = candidates.ToList();
        var parent = Enumerable.Range(0, items.Count).ToArray();

        int Root(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        var firstByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            foreach (var key in GetKeys(items[i], options))
            {
                if (firstByKey.TryGetValue(key, out var other))
                {
                    parent[Root(i)] = Root(other);
                }
                else
                {
                    firstByKey[key] = i;
                }
            }
        }

        var groups = new List<DuplicateGroup>();
        var conflicts = new List<DuplicateGroup>();
        foreach (var set in Enumerable.Range(0, items.Count).GroupBy(Root).Where(g => g.Count() > 1))
        {
            var members = set.Select(i => items[i]).ToList();
            var reason = ConflictingIdReason(members) ?? FileNameReason(members);
            if (reason is not null)
            {
                conflicts.Add(new DuplicateGroup(members, reason));
            }
            else
            {
                groups.Add(new DuplicateGroup(members));
            }
        }

        return new DuplicateSearchResult(groups, conflicts);
    }

    /// <summary>Gets the match keys for one item. Two items with any key in common are duplicates.</summary>
    public static IEnumerable<string> GetKeys(MediaCandidate item, MatchOptions options)
    {
        var scope = (options.OnlyWithinSameLibrary ? item.LibraryId?.ToString("N") ?? "nolib" : "any")
            + "|" + item.Kind.ToString();

        if (item.Kind == CandidateKind.Movie)
        {
            return GetIdentityKeys(item, scope, options, hasNumbers: false);
        }

        // An episode is only unique inside its series, so every episode key starts with a series key.
        var hasNumbers = item.SeasonNumber.HasValue && item.EpisodeNumber.HasValue;
        var keys = new List<string>();
        foreach (var series in item.SeriesKeys)
        {
            var seriesScope = scope + "|" + series.ToLowerInvariant();
            if (hasNumbers)
            {
                keys.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{seriesScope}|s{item.SeasonNumber}e{item.EpisodeNumber}-{item.EpisodeNumberEnd ?? item.EpisodeNumber}"));
            }

            // Numbered episodes match on their numbers only. Episode provider ids are not trusted as links:
            // when a provider's episode order differs from the files, Jellyfin gives two files the same record.
            if (!hasNumbers)
            {
                keys.AddRange(GetIdentityKeys(item, seriesScope, options, hasNumbers));
            }
        }

        return keys;
    }

    private static IEnumerable<string> GetIdentityKeys(MediaCandidate item, string scope, MatchOptions options, bool hasNumbers)
    {
        var anyProvider = false;
        foreach (var provider in IdentityProviders)
        {
            var value = GetProviderId(item, provider);
            if (value is not null)
            {
                anyProvider = true;
                yield return $"{scope}|{provider.ToLowerInvariant()}:{value}";
            }
        }

        if (!anyProvider && !hasNumbers && options.MatchOnTitleWhenNoProviderIds)
        {
            var title = NormalizeTitle(item.Name);
            if (title.Length > 0)
            {
                yield return string.Create(CultureInfo.InvariantCulture, $"{scope}|title:{title}|{item.Year}");
            }
        }
    }

    /// <summary>Lowercases, strips accents and punctuation, and collapses spaces, so "Amélie!" matches "amelie".</summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var decomposed = title.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static string? ConflictingIdReason(IReadOnlyList<MediaCandidate> items)
    {
        foreach (var provider in IdentityProviders)
        {
            var distinct = items
                .Select(i => GetProviderId(i, provider))
                .Where(v => v is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            if (distinct > 1)
            {
                return "different " + provider + " ids";
            }
        }

        return null;
    }

    private static string? FileNameReason(IReadOnlyList<MediaCandidate> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                var reason = FileNameSignals.Disagreement(items[i], items[j]);
                if (reason is not null)
                {
                    return reason;
                }
            }
        }

        return null;
    }

    private static string? GetProviderId(MediaCandidate item, string provider)
    {
        foreach (var pair in item.ProviderIds)
        {
            if (string.Equals(pair.Key, provider, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
            {
                return pair.Value.Trim();
            }
        }

        return null;
    }
}
