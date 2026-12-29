using System;
using System.IO;
using System.Text.Json;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Storage;

public interface ISettingsStore
{
    AppSettings Current { get; }
    void Save();
}

/// <summary>Persists UI preferences (window geometry, splitter ratio, last scope, filter).</summary>
public sealed class SettingsStore : ISettingsStore
{
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public AppSettings Current { get; private set; }

    public SettingsStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? DefaultPath() : path;
        Current = Load();
    }

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "settings.json");

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var json = JsonSerializer.Serialize(Current, JsonOpts);
            File.WriteAllText(_path, json);
        }
        catch
        {
            // Non-critical persistence error.
        }
    }

    /// <summary>Clamps window coordinates into the visible work area.</summary>
    public static (double Left, double Top, double Width, double Height) ClampBounds(
        AppSettings s,
        double areaLeft, double areaTop, double areaWidth, double areaHeight)
    {
        var w = Math.Clamp(double.IsNaN(s.WindowWidth) ? 1280 : s.WindowWidth, 900, Math.Max(900, areaWidth));
        var h = Math.Clamp(double.IsNaN(s.WindowHeight) ? 780 : s.WindowHeight, 580, Math.Max(580, areaHeight));
        var left = s.WindowLeft ?? (areaLeft + (areaWidth - w) / 2);
        var top = s.WindowTop ?? (areaTop + (areaHeight - h) / 2);
        left = Math.Clamp(left, areaLeft, Math.Max(areaLeft, areaLeft + areaWidth - w));
        top = Math.Clamp(top, areaTop, Math.Max(areaTop, areaTop + areaHeight - h));
        return (left, top, w, h);
    }

    private AppSettings Load()
    {
        if (!File.Exists(_path)) return new AppSettings();
        try
        {
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }
}
