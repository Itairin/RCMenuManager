using System;
using System.IO;
using System.Text.Json;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Storage;

/// <summary>
/// Persists a single user action across UAC elevation relaunch. Only consumed
/// when <c>--resume</c> is present and expires after <see cref="MaxAge"/>.
/// </summary>
public sealed class PendingElevationStore
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private readonly string _path;

    public PendingElevationStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? DefaultPath() : path;
    }

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "pending-action.json");

    public void Save(PendingElevationAction action)
    {
        action.CreatedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.WriteAllText(_path, JsonSerializer.Serialize(action, new JsonSerializerOptions { WriteIndented = true }));
    }

    public PendingElevationAction? Peek(DateTime? nowUtc = null)
    {
        if (!File.Exists(_path)) return null;
        try
        {
            var action = JsonSerializer.Deserialize<PendingElevationAction>(File.ReadAllText(_path));
            if (action is null) return null;
            var now = nowUtc ?? DateTime.UtcNow;
            if (now - action.CreatedUtc > MaxAge) return null;
            return action;
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
