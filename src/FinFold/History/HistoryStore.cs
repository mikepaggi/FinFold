using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace FinFold.History;

/// <summary>
/// A small, capped history of what FinFold did, saved to <c>&lt;data&gt;/finfold/history.json</c>.
/// Keeps at most <see cref="MaxEntries"/> merges and playlist repairs, <see cref="MaxRuns"/> passes,
/// and nothing older than <see cref="MaxAgeDays"/> days.
/// </summary>
public class HistoryStore
{
    /// <summary>Most merges and most playlist repairs kept (each).</summary>
    public const int MaxEntries = 500;

    /// <summary>Most merge passes kept.</summary>
    public const int MaxRuns = 100;

    /// <summary>Entries older than this are dropped.</summary>
    public const int MaxAgeDays = 90;

    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _lock = new();
    private readonly string? _file;
    private readonly ILogger<HistoryStore>? _logger;
    private readonly Func<DateTime> _now;
    private HistoryData _data;

    /// <summary>Initializes a new instance of the <see cref="HistoryStore"/> class.</summary>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    public HistoryStore(IApplicationPaths appPaths, ILogger<HistoryStore> logger)
        : this(Path.Combine(appPaths.DataPath, "finfold", "history.json"), logger, null)
    {
    }

    /// <summary>Initializes a new instance with a custom file (null keeps it in memory) and clock. Used by tests.</summary>
    /// <param name="file">The file, or null.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="now">The clock.</param>
    internal HistoryStore(string? file, ILogger<HistoryStore>? logger = null, Func<DateTime>? now = null)
    {
        _file = file;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
        _data = Load();
    }

    /// <summary>Gets a copy of the history, newest first.</summary>
    /// <returns>The history.</returns>
    public HistoryData Read()
    {
        lock (_lock)
        {
            return new HistoryData
            {
                Runs = _data.Runs.ToList(),
                Merges = _data.Merges.ToList(),
                PlaylistRepairs = _data.PlaylistRepairs.ToList(),
            };
        }
    }

    /// <summary>
    /// Records a merge pass and the merges it made. A dry run replaces the merges of the previous
    /// dry run, so repeated scans with Dry run on don't fill the history with the same list.
    /// </summary>
    /// <param name="run">The pass.</param>
    /// <param name="merges">Its merges.</param>
    public void RecordRun(MergeRunRecord run, IReadOnlyList<MergeRecord> merges)
    {
        lock (_lock)
        {
            if (run.DryRun)
            {
                _data.Merges.RemoveAll(m => m.DryRun);
            }

            _data.Runs.Insert(0, run);
            _data.Merges.InsertRange(0, merges.OrderByDescending(m => m.TimeUtc));
            PruneAndSave();
        }
    }

    /// <summary>Records a playlist repair.</summary>
    /// <param name="repair">The repair.</param>
    public void RecordPlaylistRepair(PlaylistRepairRecord repair)
    {
        lock (_lock)
        {
            _data.PlaylistRepairs.Insert(0, repair);
            PruneAndSave();
        }
    }

    /// <summary>Forgets everything.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _data = new HistoryData();
            Save();
        }
    }

    // Caller holds _lock.
    private void PruneAndSave()
    {
        var cutoff = _now().AddDays(-MaxAgeDays);
        _data.Runs.RemoveAll(r => r.FinishedUtc < cutoff);
        _data.Merges.RemoveAll(m => m.TimeUtc < cutoff);
        _data.PlaylistRepairs.RemoveAll(p => p.TimeUtc < cutoff);
        Trim(_data.Runs, MaxRuns);
        Trim(_data.Merges, MaxEntries);
        Trim(_data.PlaylistRepairs, MaxEntries);
        Save();
    }

    private static void Trim<T>(List<T> list, int max)
    {
        if (list.Count > max)
        {
            list.RemoveRange(max, list.Count - max);
        }
    }

    private HistoryData Load()
    {
        if (_file is null || !File.Exists(_file))
        {
            return new HistoryData();
        }

        try
        {
            var data = JsonSerializer.Deserialize<HistoryData>(File.ReadAllText(_file), _json) ?? new HistoryData();
            data.Runs ??= [];
            data.Merges ??= [];
            data.PlaylistRepairs ??= [];
            return data;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FinFold: could not read {File}; starting with an empty history", _file);
            return new HistoryData();
        }
    }

    private void Save()
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data, _json));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "FinFold: could not save {File}", _file);
        }
    }
}
