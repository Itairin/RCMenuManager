using System;
using System.Linq;
using Microsoft.Win32;

namespace RCMenuManager.Domain;

/// <summary>
/// A single actual registry value (name, kind, data) read from a menu entry's key.
/// Enables full inspection and direct editing of every underlying value.
/// </summary>
public sealed record RegistryRawValue(string Name, RegistryValueKind Kind, object? Value)
{
    public bool IsDefault => string.IsNullOrEmpty(Name);

    public string DisplayName => IsDefault ? "(默认)" : Name;

    public string KindText => Kind switch
    {
        RegistryValueKind.String => "REG_SZ",
        RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
        RegistryValueKind.DWord => "REG_DWORD",
        RegistryValueKind.QWord => "REG_QWORD",
        RegistryValueKind.Binary => "REG_BINARY",
        RegistryValueKind.MultiString => "REG_MULTI_SZ",
        RegistryValueKind.None => "REG_NONE",
        _ => Kind.ToString(),
    };

    public string DisplayValue => FormatValue(Kind, Value);

    public static string FormatValue(RegistryValueKind kind, object? value)
    {
        if (value is null) return string.Empty;
        return kind switch
        {
            RegistryValueKind.DWord when value is int i => $"0x{unchecked((uint)i):X8} ({unchecked((uint)i)})",
            RegistryValueKind.DWord when value is uint u => $"0x{u:X8} ({u})",
            RegistryValueKind.QWord when value is long l => $"0x{unchecked((ulong)l):X16} ({unchecked((ulong)l)})",
            RegistryValueKind.QWord when value is ulong ul => $"0x{ul:X16} ({ul})",
            RegistryValueKind.Binary when value is byte[] bytes => bytes.Length == 0
                ? "(空字节)"
                : string.Join(" ", bytes.Select(b => b.ToString("X2"))),
            RegistryValueKind.MultiString when value is string[] lines => string.Join("\n", lines),
            RegistryValueKind.None when value is byte[] empty => empty.Length == 0
                ? "(空)"
                : string.Join(" ", empty.Select(b => b.ToString("X2"))),
            _ => Convert.ToString(value) ?? string.Empty,
        };
    }

    /// <summary>Parses a user-entered string back into the appropriate CLR value for <paramref name="kind"/>.</summary>
    public static object ParseUserValue(RegistryValueKind kind, string rawText)
    {
        rawText ??= string.Empty;
        return kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => rawText,
            RegistryValueKind.DWord => ParseDWord(rawText),
            RegistryValueKind.QWord => ParseQWord(rawText),
            RegistryValueKind.MultiString => rawText
                .Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.None),
            RegistryValueKind.Binary or RegistryValueKind.None => ParseHexBytes(rawText),
            _ => rawText,
        };
    }

    private static int ParseDWord(string text)
    {
        var t = text.Trim();
        if (string.IsNullOrEmpty(t)) return 0;
        // Support "0x1234 (4660)" format from DisplayValue.
        var paren = t.IndexOf('(');
        if (paren > 0) t = t[..paren].Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return unchecked((int)Convert.ToUInt32(t[2..], 16));
        if (uint.TryParse(t, out var u)) return unchecked((int)u);
        return int.Parse(t);
    }

    private static long ParseQWord(string text)
    {
        var t = text.Trim();
        if (string.IsNullOrEmpty(t)) return 0L;
        var paren = t.IndexOf('(');
        if (paren > 0) t = t[..paren].Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return unchecked((long)Convert.ToUInt64(t[2..], 16));
        if (ulong.TryParse(t, out var u)) return unchecked((long)u);
        return long.Parse(t);
    }

    private static byte[] ParseHexBytes(string text)
    {
        var tokens = text
            .Split(new[] { ' ', ',', '\t', '\r', '\n', '-' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return Array.Empty<byte>();
        var result = new byte[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
            result[i] = Convert.ToByte(tokens[i], 16);
        return result;
    }
}
