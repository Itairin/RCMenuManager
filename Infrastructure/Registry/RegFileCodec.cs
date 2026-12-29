using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Registry;

/// <summary>
/// Pure C# Windows Registry Editor Version 5.00 (<c>.reg</c>) serializer and importer.
/// Eliminates the external <c>reg.exe</c> dependency completely: works even in
/// locked-down environments, supports all standard value types, Unicode names/data,
/// line continuations, key/value deletion markers, and exact subtree rollback.
/// </summary>
public static class RegFileCodec
{
    private const string Header = "Windows Registry Editor Version 5.00";

    public static void ExportSubTree(IRegistryStore store, RegistryLocation root, string outputPath)
    {
        if (!store.KeyExists(root.Hive, root.SubKey))
            throw new InvalidOperationException($"目标注册表项不存在：{root.FullPath}");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var sb = new StringBuilder(1024);
        sb.Append(Header).Append("\r\n\r\n");
        WriteKeyRecursive(store, root, sb);

        // UTF-16 LE with BOM is the native format of regedit.exe.
        File.WriteAllText(outputPath, sb.ToString(), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
    }

    private static void WriteKeyRecursive(IRegistryStore store, RegistryLocation loc, StringBuilder sb)
    {
        sb.Append('[').Append(loc.FullLongPath).Append("]\r\n");

        foreach (var raw in store.GetAllValues(loc.Hive, loc.SubKey))
        {
            var left = raw.IsDefault ? "@" : $"\"{EscapeString(raw.Name)}\"";
            sb.Append(left).Append('=');
            AppendFormattedValue(sb, raw.Kind, raw.Value);
            sb.Append("\r\n");
        }
        sb.Append("\r\n");

        foreach (var child in store.GetSubKeyNames(loc.Hive, loc.SubKey))
            WriteKeyRecursive(store, loc.Child(child), sb);
    }

    private static void AppendFormattedValue(StringBuilder sb, RegistryValueKind kind, object? value)
    {
        switch (kind)
        {
            case RegistryValueKind.String:
                sb.Append('"').Append(EscapeString(value as string ?? string.Empty)).Append('"');
                break;

            case RegistryValueKind.ExpandString:
            {
                var bytes = EncodeUtf16NullTerminated(value as string ?? string.Empty);
                AppendHex(sb, "hex(2):", bytes);
                break;
            }

            case RegistryValueKind.MultiString:
            {
                var lines = value as string[] ?? Array.Empty<string>();
                var combined = string.Join("\0", lines) + "\0";
                var bytes = EncodeUtf16NullTerminated(combined);
                AppendHex(sb, "hex(7):", bytes);
                break;
            }

            case RegistryValueKind.DWord:
            {
                var u = value switch
                {
                    int i => unchecked((uint)i),
                    uint ui => ui,
                    _ => 0u,
                };
                sb.Append("dword:").Append(u.ToString("x8"));
                break;
            }

            case RegistryValueKind.QWord:
            {
                var ul = value switch
                {
                    long l => unchecked((ulong)l),
                    ulong u64 => u64,
                    _ => 0UL,
                };
                AppendHex(sb, "hex(b):", BitConverter.GetBytes(ul));
                break;
            }

            case RegistryValueKind.Binary:
                AppendHex(sb, "hex:", value as byte[] ?? Array.Empty<byte>());
                break;

            case RegistryValueKind.None:
                AppendHex(sb, "hex(0):", value as byte[] ?? Array.Empty<byte>());
                break;

            default:
                sb.Append('"').Append(EscapeString(Convert.ToString(value) ?? string.Empty)).Append('"');
                break;
        }
    }

    private static byte[] EncodeUtf16NullTerminated(string text)
    {
        var raw = Encoding.Unicode.GetBytes(text);
        var result = new byte[raw.Length + 2];
        Buffer.BlockCopy(raw, 0, result, 0, raw.Length);
        return result;
    }

    private static void AppendHex(StringBuilder sb, string prefix, byte[] bytes)
    {
        sb.Append(prefix);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(bytes[i].ToString("x2"));
        }
    }

    /// <summary>
    /// Imports a .reg file into <paramref name="store"/>. When <paramref name="cleanTargetRoot"/>
    /// is true and the file targets a single root key, deletes that existing subtree first
    /// so rollback leaves no stray keys or values created after the snapshot.
    /// </summary>
    public static void ImportFile(
        IRegistryStore store,
        string filePath,
        bool cleanTargetRoot = false,
        bool allowAclTakeover = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("备份文件不存在", filePath);

        var content = ReadTextAutoEncoding(filePath);
        var logicalLines = JoinContinuationLines(content);

        if (cleanTargetRoot)
        {
            var primary = FindPrimaryLocationFromLines(logicalLines);
            if (primary is not null && store.KeyExists(primary.Value.Hive, primary.Value.SubKey))
                store.DeleteSubKeyTree(primary.Value.Hive, primary.Value.SubKey, allowAclTakeover);
        }

        RegistryLocation? current = null;
        foreach (var rawLine in logicalLines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') ||
                line.StartsWith(Header, StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var body = line[1..^1];
                if (body.StartsWith('-'))
                {
                    if (RegistryLocation.TryParse(body[1..], out var delLoc))
                        store.DeleteSubKeyTree(delLoc.Hive, delLoc.SubKey, allowAclTakeover);
                    current = null;
                }
                else if (RegistryLocation.TryParse(body, out var loc))
                {
                    current = loc;
                    store.CreateSubKey(loc.Hive, loc.SubKey, allowAclTakeover);
                }
                else
                {
                    current = null;
                }
                continue;
            }

            if (current is null) continue;
            ApplyValueLine(store, current.Value, line, allowAclTakeover);
        }
    }

    /// <summary>Reads the first key header in a .reg file (handles UTF-16 LE/BE and UTF-8).</summary>
    public static RegistryLocation? ReadPrimaryLocation(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            var content = ReadTextAutoEncoding(filePath);
            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var t = line.Trim();
                if (!t.StartsWith('[') || !t.EndsWith(']')) continue;
                var body = t[1..^1];
                if (body.StartsWith('-')) body = body[1..];
                if (RegistryLocation.TryParse(body, out var loc))
                    return loc;
            }
        }
        catch
        {
            // Malformed or inaccessible file.
        }
        return null;
    }

    private static RegistryLocation? FindPrimaryLocationFromLines(IReadOnlyList<string> lines)
    {
        var keys = new List<RegistryLocation>();
        foreach (var raw in lines)
        {
            var t = raw.Trim();
            if (!t.StartsWith('[') || !t.EndsWith(']')) continue;
            var body = t[1..^1];
            if (body.StartsWith('-')) continue;
            if (RegistryLocation.TryParse(body, out var loc))
                keys.Add(loc);
        }
        if (keys.Count == 0) return null;
        // Shortest path that prefixes all other keys in the file is the root.
        var shortest = keys.OrderBy(k => k.SubKey.Length).First();
        var prefix = shortest.SubKey + "\\";
        var allUnderRoot = keys.All(k =>
            k.Hive == shortest.Hive &&
            (string.Equals(k.SubKey, shortest.SubKey, StringComparison.OrdinalIgnoreCase) ||
             k.SubKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        return allUnderRoot ? shortest : null;
    }

    private static void ApplyValueLine(IRegistryStore store, RegistryLocation loc, string line, bool allowAclTakeover)
    {
        string valueName;
        string rhs;

        if (line.StartsWith("@=", StringComparison.Ordinal))
        {
            valueName = string.Empty;
            rhs = line[2..].TrimStart();
        }
        else if (line.StartsWith('"'))
        {
            var (parsedName, endIdx) = ParseQuotedString(line, 0);
            valueName = parsedName;
            var eq = line.IndexOf('=', endIdx);
            if (eq < 0) return;
            rhs = line[(eq + 1)..].TrimStart();
        }
        else
        {
            return;
        }

        if (rhs == "-")
        {
            store.DeleteValue(loc.Hive, loc.SubKey, valueName, allowAclTakeover);
            return;
        }

        if (rhs.StartsWith('"'))
        {
            var (str, _) = ParseQuotedString(rhs, 0);
            store.SetValue(loc.Hive, loc.SubKey, valueName, str, RegistryValueKind.String, allowAclTakeover);
            return;
        }

        if (rhs.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
        {
            var hex = rhs[6..].Trim();
            var u = Convert.ToUInt32(hex, 16);
            store.SetValue(loc.Hive, loc.SubKey, valueName, unchecked((int)u), RegistryValueKind.DWord, allowAclTakeover);
            return;
        }

        if (rhs.StartsWith("hex:", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = ParseHexSequence(rhs[4..]);
            store.SetValue(loc.Hive, loc.SubKey, valueName, bytes, RegistryValueKind.Binary, allowAclTakeover);
            return;
        }

        if (rhs.StartsWith("hex(", StringComparison.OrdinalIgnoreCase))
        {
            var close = rhs.IndexOf("):", StringComparison.Ordinal);
            if (close < 0) return;
            var typeToken = rhs[4..close].Trim().ToLowerInvariant();
            var bytes = ParseHexSequence(rhs[(close + 2)..]);
            switch (typeToken)
            {
                case "0":
                    store.SetValue(loc.Hive, loc.SubKey, valueName, bytes, RegistryValueKind.None, allowAclTakeover);
                    break;
                case "2":
                    store.SetValue(loc.Hive, loc.SubKey, valueName, DecodeUtf16String(bytes), RegistryValueKind.ExpandString, allowAclTakeover);
                    break;
                case "7":
                    store.SetValue(loc.Hive, loc.SubKey, valueName, DecodeUtf16MultiString(bytes), RegistryValueKind.MultiString, allowAclTakeover);
                    break;
                case "b":
                {
                    var padded = new byte[8];
                    Buffer.BlockCopy(bytes, 0, padded, 0, Math.Min(bytes.Length, 8));
                    store.SetValue(loc.Hive, loc.SubKey, valueName, BitConverter.ToInt64(padded, 0), RegistryValueKind.QWord, allowAclTakeover);
                    break;
                }
                default:
                    store.SetValue(loc.Hive, loc.SubKey, valueName, bytes, RegistryValueKind.Binary, allowAclTakeover);
                    break;
            }
        }
    }

    private static string DecodeUtf16String(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        var text = Encoding.Unicode.GetString(bytes);
        var nul = text.IndexOf('\0');
        return nul >= 0 ? text[..nul] : text;
    }

    private static string[] DecodeUtf16MultiString(byte[] bytes)
    {
        if (bytes.Length == 0) return Array.Empty<string>();
        var text = Encoding.Unicode.GetString(bytes);
        // Strip trailing double-null terminator.
        text = text.TrimEnd('\0');
        return text.Length == 0 ? Array.Empty<string>() : text.Split('\0');
    }

    private static byte[] ParseHexSequence(string raw)
    {
        var parts = raw.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            bytes[i] = Convert.ToByte(parts[i], 16);
        return bytes;
    }

    private static string EscapeString(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static (string value, int nextIndex) ParseQuotedString(string line, int startQuote)
    {
        var sb = new StringBuilder();
        var i = startQuote + 1;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length)
            {
                sb.Append(line[i + 1]);
                i += 2;
                continue;
            }
            if (c == '"')
                return (sb.ToString(), i + 1);
            sb.Append(c);
            i++;
        }
        return (sb.ToString(), i);
    }

    private static List<string> JoinContinuationLines(string content)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmedEnd = line.TrimEnd();
            if (trimmedEnd.EndsWith('\\') && !trimmedEnd.EndsWith("\\\\", StringComparison.Ordinal))
            {
                current.Append(trimmedEnd[..^1].TrimEnd());
                continue;
            }
            if (current.Length > 0)
            {
                current.Append(line.TrimStart());
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                result.Add(line);
            }
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static string ReadTextAutoEncoding(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }
}
