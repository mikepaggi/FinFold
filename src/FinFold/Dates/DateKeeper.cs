using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FinFold.Merging;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace FinFold.Dates;

/// <summary>A movie or episode as the last pass saw it.</summary>
public sealed class KnownItem
{
    /// <summary>Gets or sets what identifies the title, so a replacement can be recognized.</summary>
    public required MediaCandidate Item { get; set; }

    /// <summary>Gets or sets the "date added".</summary>
    public DateTime DateAdded { get; set; }

    /// <summary>Gets or sets when the file was last changed. Tells an overwritten file from a date edited by hand.</summary>
    public DateTime FileModified { get; set; }
}

/// <summary>The "date added" of a file that was removed or overwritten, waiting for its replacement.</summary>
public sealed class RememberedDate
{
    /// <summary>Gets or sets what identifies the title.</summary>
    public required MediaCandidate Item { get; set; }

    /// <summary>Gets or sets the date to give the replacement.</summary>
    public DateTime DateAdded { get; set; }

    /// <summary>Gets or sets when FinFold noticed the file was gone or changed.</summary>
    public DateTime RememberedUtc { get; set; }
}

/// <summary>
/// Remembers when each movie and episode was added, so the date survives when its file is replaced. Jellyfin
/// loses it in two ways: a new file name is a brand new item, and an overwritten file gets its date reset
/// (with "Use file creation date", Jellyfin's default). Each pass compares the library with what the previous pass saw.
/// Both lists are saved to <c>&lt;data&gt;/finfold/dates.json</c>, so a restart in between doesn't matter.
/// </summary>
public class DateKeeper
{
    private readonly object _lock = new();
    private readonly string? _file;
    private readonly ILogger<DateKeeper>? _logger;
    private readonly Func<DateTime> _now;
    private Dictionary<Guid, KnownItem> _known = [];
    private List<RememberedDate> _remembered = [];
    private HashSet<string> _seriesBefore = [];
    private string? _saved;

    /// <summary>Initializes a new instance of the <see cref="DateKeeper"/> class.</summary>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    public DateKeeper(IApplicationPaths appPaths, ILogger<DateKeeper> logger)
        : this(Path.Combine(appPaths.DataPath, "finfold", "dates.json"), logger, null)
    {
    }

    /// <summary>Initializes a new instance with a custom file (null keeps it in memory) and clock. Used by tests.</summary>
    /// <param name="file">The file, or null.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="now">The clock.</param>
    internal DateKeeper(string? file, ILogger<DateKeeper>? logger = null, Func<DateTime>? now = null)
    {
        _file = file;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
        Load();
    }

    /// <summary>Gets the dates still waiting for a replacement file.</summary>
    public IReadOnlyList<RememberedDate> Remembered
    {
        get
        {
            lock (_lock)
            {
                return _remembered.ToList();
            }
        }
    }

    /// <summary>
    /// Says whether an item's file was overwritten and its date reset since the last pass. A later date on an
    /// unchanged file is left alone: someone edited it.
    /// </summary>
    /// <param name="id">The item id.</param>
    /// <param name="dateAdded">Its date added now.</param>
    /// <param name="fileModified">Its file's modification date now.</param>
    /// <returns>True when the date was reset by a new file.</returns>
    public bool WasOverwritten(Guid id, DateTime dateAdded, DateTime fileModified)
    {
        lock (_lock)
        {
            return _known.TryGetValue(id, out var before) && IsReset(before, dateAdded, fileModified);
        }
    }

    /// <summary>Compares the library with the last pass and remembers the dates of removed and overwritten files.</summary>
    /// <param name="current">The library now.</param>
    /// <param name="stillExists">Whether an item that is not in <paramref name="current"/> is still in the library (for example as a version of another item).</param>
    /// <param name="retentionDays">How long a date waits for its replacement.</param>
    public void Observe(IReadOnlyCollection<KnownItem> current, Func<Guid, bool> stillExists, int retentionDays)
    {
        lock (_lock)
        {
            var now = _now();
            _remembered.RemoveAll(r => r.RememberedUtc < now.AddDays(-Math.Max(1, retentionDays)));

            var byId = current.ToDictionary(k => k.Item.Id);
            foreach (var before in _known.Values.Where(k => k.DateAdded > DateTime.MinValue))
            {
                var lost = byId.TryGetValue(before.Item.Id, out var after)
                    ? IsReset(before, after.DateAdded, after.FileModified)
                    : !stillExists(before.Item.Id);
                if (lost)
                {
                    _remembered.Add(new RememberedDate { Item = before.Item, DateAdded = before.DateAdded, RememberedUtc = now });
                }
            }

            _seriesBefore = _known.Values.SelectMany(k => k.Item.SeriesKeys).ToHashSet(StringComparer.Ordinal);

            // From here on this is what we know, even if the pass fails before it records the final dates.
            _known = byId;
            Save();
        }
    }

    /// <summary>Finds the items in the library that replace a remembered file.</summary>
    /// <param name="current">The library now.</param>
    /// <param name="options">The match settings.</param>
    /// <returns>Each remembered date with the items it belongs to.</returns>
    public IReadOnlyList<(RememberedDate Date, IReadOnlyList<Guid> Items)> FindReplacements(IReadOnlyCollection<MediaCandidate> current, MatchOptions options)
    {
        var remembered = Remembered;
        if (remembered.Count == 0)
        {
            return [];
        }

        // The library is checked separately, because it can be unknown for an item.
        var anyLibrary = options with { OnlyWithinSameLibrary = false };
        var byKey = current
            .SelectMany(c => DuplicateFinder.GetKeys(c, anyLibrary).Select(key => (key, c)))
            .ToLookup(p => p.key, p => p.c, StringComparer.OrdinalIgnoreCase);
        var ids = current.Select(c => c.Id).ToHashSet();

        var result = new List<(RememberedDate, IReadOnlyList<Guid>)>();
        foreach (var date in remembered)
        {
            var matches = DuplicateFinder.GetKeys(date.Item, anyLibrary)
                .SelectMany(key => byKey[key])
                .Where(c => !c.Id.Equals(date.Item.Id)
                    && (!options.OnlyWithinSameLibrary || c.LibraryId is null || date.Item.LibraryId is null || c.LibraryId == date.Item.LibraryId)
                    && DuplicateFinder.Find([date.Item, c], anyLibrary).Groups.Count == 1) // same checks as a merge
                .Select(c => c.Id)
                .Distinct()
                .ToList();
            if (ids.Contains(date.Item.Id))
            {
                matches.Add(date.Item.Id); // same path, so the same item
            }

            if (matches.Count > 0)
            {
                result.Add((date, matches));
            }
        }

        return result;
    }

    /// <summary>Says whether any episode of a series was in the library before the last <see cref="Observe"/>.</summary>
    /// <param name="seriesId">The series id.</param>
    /// <returns>True when the series is not new.</returns>
    public bool KnowsSeries(Guid seriesId)
    {
        lock (_lock)
        {
            return _seriesBefore.Contains(MediaCandidate.SeriesItemKey(seriesId));
        }
    }

    /// <summary>Records the library as this pass leaves it, and drops the dates that were handed over.</summary>
    /// <param name="current">The library now.</param>
    /// <param name="done">The remembered dates that are no longer needed.</param>
    public void Finish(IReadOnlyCollection<KnownItem> current, IReadOnlyCollection<RememberedDate> done)
    {
        lock (_lock)
        {
            _known = current.ToDictionary(k => k.Item.Id);
            _remembered.RemoveAll(done.Contains);
            Save();
        }
    }

    /// <summary>Forgets everything, for when the setting is turned off.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            if (_known.Count > 0 || _remembered.Count > 0)
            {
                _known = [];
                _remembered = [];
                Save();
            }
        }
    }

    private static bool IsReset(KnownItem before, DateTime dateAdded, DateTime fileModified)
        => before.DateAdded > DateTime.MinValue && dateAdded > before.DateAdded && fileModified != before.FileModified;

    private void Load()
    {
        if (_file is null || !File.Exists(_file))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(_file));
            _known = (data?.Known ?? []).ToDictionary(k => k.Item.Id);
            _remembered = data?.Remembered ?? [];
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FinFold: could not read {File}; dates are remembered again from the next run on", _file);
            _known = [];
            _remembered = [];
        }
    }

    // Caller holds _lock.
    private void Save()
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(new Data { Known = _known.Values.ToList(), Remembered = _remembered });
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            if (hash == _saved)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _file, overwrite: true);
            _saved = hash;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FinFold: could not save {File}", _file);
        }
    }

    private sealed class Data
    {
        public List<KnownItem> Known { get; set; } = [];

        public List<RememberedDate> Remembered { get; set; } = [];
    }
}
