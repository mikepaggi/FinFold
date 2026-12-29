using System;
using System.Collections.Generic;

namespace FinFold.Merging;

/// <summary>What kind of item a candidate is.</summary>
public enum CandidateKind
{
    Movie,
    Episode
}

/// <summary>
/// A plain snapshot of a library item, so duplicate detection can be tested without a Jellyfin server.
/// </summary>
public sealed record MediaCandidate
{
    public required Guid Id { get; init; }

    public required CandidateKind Kind { get; init; }

    public string? Name { get; init; }

    public int? Year { get; init; }

    /// <summary>Gets the file path, used to check that file names agree before merging.</summary>
    public string? Path { get; init; }

    /// <summary>Gets provider ids of the item itself, for example Tmdb, Imdb, Tvdb.</summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>();

    /// <summary>Gets the library (collection folder) the item lives in, or null when unknown.</summary>
    public Guid? LibraryId { get; init; }

    /// <summary>Gets keys for the series of an episode (each series provider id, else the series item id).</summary>
    public IReadOnlyList<string> SeriesKeys { get; init; } = Array.Empty<string>();

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public int? EpisodeNumberEnd { get; init; }

    /// <summary>Gets the series key for a series item id.</summary>
    /// <param name="seriesId">The series id.</param>
    /// <returns>The key.</returns>
    public static string SeriesItemKey(Guid seriesId) => "series:" + seriesId.ToString("N");
}
