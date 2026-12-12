using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;

namespace FinFold.Playlists;

/// <summary>
/// Describes "the same piece of content" independently of the file it lives in, so a playlist
/// entry can be matched to a replacement item after the original file is replaced or upgraded.
/// </summary>
public sealed class ItemFingerprint
{
    // Provider ids that identify one specific movie / episode / track. Album, artist and series ids
    // are left out on purpose: they are shared by many items and would cause false matches.
    private static readonly string[] _identityProviders =
    [
        "Imdb",
        "Tmdb",
        "Tvdb",
        "MusicBrainzTrack",
        "MusicBrainzRecording",
    ];

    /// <summary>Gets or sets the item kind, e.g. Movie, Episode, Audio.</summary>
    public BaseItemKind Kind { get; set; }

    /// <summary>Gets or sets the display name, kept for logging only.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets provider keys like "Imdb=tt0111161". Any shared key is a strong match.</summary>
    public List<string> ProviderKeys { get; set; } = [];

    /// <summary>Gets or sets a normalized name-based key, used only when no provider ids are known.</summary>
    public string NameKey { get; set; } = string.Empty;

    /// <summary>Builds a fingerprint from a library item.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The fingerprint.</returns>
    public static ItemFingerprint From(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var fp = new ItemFingerprint
        {
            Kind = item.GetBaseItemKind(),
            Name = item.Name ?? string.Empty,
        };

        foreach (var provider in _identityProviders)
        {
            if (item.ProviderIds is not null
                && item.ProviderIds.TryGetValue(provider, out var value)
                && !string.IsNullOrWhiteSpace(value))
            {
                fp.ProviderKeys.Add(provider + "=" + value.Trim());
            }
        }

        fp.NameKey = BuildNameKey(item);
        return fp;
    }

    /// <summary>
    /// Decides whether <paramref name="other"/> is the same content.
    /// Provider ids win when both sides have them; otherwise falls back to the name key.
    /// </summary>
    /// <param name="other">The candidate.</param>
    /// <param name="allowNameOnly">Whether a name-only match is accepted.</param>
    /// <returns>The match strength.</returns>
    public MatchStrength Compare(ItemFingerprint other, bool allowNameOnly)
    {
        if (other.Kind != Kind)
        {
            return MatchStrength.None;
        }

        if (ProviderKeys.Count > 0 && other.ProviderKeys.Count > 0)
        {
            // Both sides are identified: they must agree, a name match is not enough.
            return ProviderKeys.Intersect(other.ProviderKeys, StringComparer.OrdinalIgnoreCase).Any()
                ? MatchStrength.Provider
                : MatchStrength.None;
        }

        if (allowNameOnly && NameKey.Length > 0 && string.Equals(NameKey, other.NameKey, StringComparison.Ordinal))
        {
            return MatchStrength.Name;
        }

        return MatchStrength.None;
    }

    private static string BuildNameKey(BaseItem item)
    {
        // GUESS: these fields are what usually stays the same when a file is swapped for a better
        // copy. Tune once tested against a real library.
        switch (item)
        {
            case Episode ep when ep.IndexNumber.HasValue:
                return Join("ep", ep.SeriesName, ep.ParentIndexNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?", ep.IndexNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            case Audio audio:
                return Join("audio", audio.Name, audio.Album, audio.Artists?.FirstOrDefault() ?? audio.AlbumArtists?.FirstOrDefault());
            default:
                return Join(item.GetBaseItemKind().ToString(), item.Name, item.ProductionYear?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static string Join(params string?[] parts)
    {
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            sb.Append('|');
            if (part is null)
            {
                continue;
            }

            foreach (var c in part.Normalize(NormalizationForm.FormKD))
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
        }

        return sb.ToString();
    }
}

/// <summary>How confidently two fingerprints match.</summary>
public enum MatchStrength
{
    /// <summary>Not the same content.</summary>
    None = 0,

    /// <summary>Same normalized name (and year / episode / album).</summary>
    Name = 1,

    /// <summary>Share an identity provider id such as IMDb or MusicBrainz recording.</summary>
    Provider = 2,
}
