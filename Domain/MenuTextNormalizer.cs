using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace RCMenuManager.Domain;

/// <summary>
/// Shared menu text normalization, access-key conversion, and curated label tables
/// for system verbs and well-known Windows CLSIDs.
/// </summary>
public static class MenuTextNormalizer
{
    private static readonly Regex ParensAccelerator = new(
        @"\s*\(\s*&?[A-Za-z0-9]\s*\)\s*",
        RegexOptions.Compiled);

    private static readonly Regex TrailingEllipsis = new(
        @"(?:\.\.\.|…)+\s*$",
        RegexOptions.Compiled);

    /// <summary>Removes Win32 access-key markers (&amp;X) for plain-text display.</summary>
    public static string StripAccessKeys(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '&')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '&')
                {
                    sb.Append('&');
                    i++;
                }
                continue;
            }
            sb.Append(raw[i]);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Converts a Win32 menu label (&amp;X) to WPF AccessText syntax (_X).</summary>
    public static string ToAccessText(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length + 4);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '_')
            {
                sb.Append("__");
            }
            else if (c == '&')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '&')
                {
                    sb.Append('&');
                    i++;
                }
                else if (i + 1 < raw.Length)
                {
                    sb.Append('_');
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Normalizes a menu label for fuzzy matching between live Explorer menus and
    /// registry entries: strips shortcut suffix after tab, accelerator parens "(O)",
    /// '&amp;' markers, trailing ellipsis, and redundant whitespace.
    /// </summary>
    public static string NormalizeForMatch(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var text = raw;
        var tab = text.IndexOf('\t');
        if (tab >= 0) text = text[..tab];
        text = ParensAccelerator.Replace(text, string.Empty);
        text = StripAccessKeys(text);
        text = TrailingEllipsis.Replace(text, string.Empty);
        return text.Trim();
    }

    private static readonly Dictionary<string, string> StandardVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["open"] = "打开",
        ["edit"] = "编辑",
        ["print"] = "打印",
        ["printto"] = "打印到",
        ["explore"] = "在资源管理器中打开",
        ["find"] = "查找...",
        ["opennewwindow"] = "在新窗口中打开",
        ["opennewprocess"] = "在新进程中打开",
        ["opennewtab"] = "在新标签页中打开",
        ["pintohome"] = "固定到快速访问",
        ["pintohomefile"] = "固定到快速访问",
        ["runas"] = "以管理员身份运行",
        ["runasuser"] = "作为其他用户运行",
        ["copyaspath"] = "复制文件地址",
        ["removeproperties"] = "删除属性和个人信息",
        ["cmd"] = "在此处打开命令窗口",
        ["powershell"] = "在此处打开 PowerShell 窗口",
        ["display"] = "显示设置",
        ["personalize"] = "个性化",
        ["properties"] = "属性",
        ["cut"] = "剪切",
        ["copy"] = "复制",
        ["paste"] = "粘贴",
        ["pastelnk"] = "粘贴快捷方式",
        ["link"] = "创建快捷方式",
        ["delete"] = "删除",
        ["rename"] = "重命名",
        ["undo"] = "撤消",
        ["refresh"] = "刷新",
        ["view"] = "查看",
        ["arrange"] = "排序方式",
        ["groupby"] = "分组依据",
        ["customize"] = "自定义文件夹",
        ["preview"] = "预览",
        ["new"] = "新建",
        ["play"] = "播放",
        ["Windows.PowerShell.Run"] = "使用 PowerShell 运行",
    };

    private static readonly Dictionary<string, string> KnownClsidLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        // DesktopBackground ExplorerCommandHandlers
        ["{5C6B744C-4CD1-5EA7-BDC6-0E6679A956BF}"] = "了解有关此图片的详细信息",
        ["{2ECAB2B4-B6A8-5482-0AE6-D1A5BF594B00}"] = "切换到下一张图片",
        ["{3C0E1E28-51F1-4130-98AC-0FBFB5FE4638}"] = "编辑贴纸",
        // Classic Windows shell extensions
        ["{F81E9010-6EA4-11CE-A7FF-00AA003CA9F6}"] = "共享 / 授予访问权限",
        ["{E2BF9676-5F8F-435C-97EB-11607A5BEDF7}"] = "共享",
        ["{09799AFB-AD67-11D1-ABCD-00C04FC30936}"] = "打开方式",
        ["{F3D06E7C-1E45-4A26-847E-F9FCDEE59BE0}"] = "复制文件地址",
        ["{7BA4C740-9E81-11CF-99D3-00AA004AE837}"] = "发送到",
        ["{D969A300-E7FF-11D0-A93B-00A0C90F2719}"] = "新建",
        ["{596AB062-B4D2-4215-9F74-E9109B0A8153}"] = "还原以前的版本",
        ["{474C98EE-CF3D-41F5-80E3-4AAB0AB04301}"] = "脱机文件",
        ["{A470F8CF-A1E8-4F65-8335-227475AA5C46}"] = "加密上下文菜单",
        ["{E61BF828-5E63-4287-BEF1-60B1A4FDE0E3}"] = "工作文件夹",
        ["{3DAD6C5D-2167-4CAE-9914-F99E41C12CFA}"] = "包含到库中",
        ["{470C0EBD-5D73-4D58-9CED-E91E22E23282}"] = "固定到开始屏幕",
        ["{A2A9545D-A0C2-42B4-9708-A0B2BADD77C8}"] = "固定到开始菜单",
        ["{90AA3A4E-1CBA-4233-B8BB-535773D48449}"] = "固定到任务栏",
        ["{0BF754AA-C967-445C-AB3D-D8FDA9BAE7EF}"] = "桌面幻灯片(下一个桌面背景)",
        ["{2854F705-3548-414C-A113-93E27C808C85}"] = "增强型存储设备",
        ["{D6791A63-E7E2-4FEE-BF52-5DED8E86E9B8}"] = "可移动驱动器操作",
        ["{FBEB8A05-BEEE-4442-804E-409D6C4515E9}"] = "格式化 / 驱动器菜单",
        ["{3D1975AF-48C6-4F8E-A182-BE0E08FA86A9}"] = "NVIDIA 控制面板",
        ["{F2E8B4A1-9C7D-4F6E-B3A5-8D2C1F4E9B7A}"] = "NVIDIA App",
        ["{504D69C0-CB52-48DF-B5B5-7161829FABC8}"] = "使用小米互传发送",
        // Well-known Win11 MSIX IExplorerCommand CLSIDs
        ["{9F156763-7844-4DC4-B2B1-901F640F5155}"] = "在终端中打开",
        ["{CA6CC9F1-867A-481E-951E-A28C5E4F01EA}"] = "在记事本中编辑",
        ["{2430F218-B743-4FD6-97BF-5C76541B4AE9}"] = "使用画图编辑",
    };

    private static readonly Dictionary<string, string[]> ClsidAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{F81E9010-6EA4-11CE-A7FF-00AA003CA9F6}"] = new[] { "共享", "授予访问权限", "Share", "Share with", "Give access to" },
        ["{E2BF9676-5F8F-435C-97EB-11607A5BEDF7}"] = new[] { "共享", "Share" },
        ["{09799AFB-AD67-11D1-ABCD-00C04FC30936}"] = new[] { "打开方式", "Open with" },
        ["{F3D06E7C-1E45-4A26-847E-F9FCDEE59BE0}"] = new[] { "复制文件地址", "复制为路径", "Copy as path" },
        ["{7BA4C740-9E81-11CF-99D3-00AA004AE837}"] = new[] { "发送到", "Send to" },
        ["{D969A300-E7FF-11D0-A93B-00A0C90F2719}"] = new[] { "新建", "New" },
        ["{596AB062-B4D2-4215-9F74-E9109B0A8153}"] = new[] { "还原以前的版本", "Restore previous versions" },
        ["{3DAD6C5D-2167-4CAE-9914-F99E41C12CFA}"] = new[] { "包含到库中", "Include in library" },
        ["{470C0EBD-5D73-4D58-9CED-E91E22E23282}"] = new[] { "固定到\"开始\"", "固定到“开始”", "固定到开始屏幕", "Pin to Start" },
        ["{A2A9545D-A0C2-42B4-9708-A0B2BADD77C8}"] = new[] { "固定到\"开始\"", "固定到“开始”", "固定到开始菜单", "Pin to Start" },
        ["{90AA3A4E-1CBA-4233-B8BB-535773D48449}"] = new[] { "固定到任务栏", "Pin to taskbar" },
        ["{3D1975AF-48C6-4F8E-A182-BE0E08FA86A9}"] = new[] { "NVIDIA 控制面板", "NVIDIA Control Panel" },
        ["{F2E8B4A1-9C7D-4F6E-B3A5-8D2C1F4E9B7A}"] = new[] { "NVIDIA App" },
        ["{0BF754AA-C967-445C-AB3D-D8FDA9BAE7EF}"] = new[] { "下一个桌面背景", "Next desktop background" },
        ["{9F156763-7844-4DC4-B2B1-901F640F5155}"] = new[] { "在终端中打开", "Open in Terminal" },
        ["{CA6CC9F1-867A-481E-951E-A28C5E4F01EA}"] = new[] { "在记事本中编辑", "在记事本中打开", "Edit in Notepad", "Open in Notepad" },
        ["{2430F218-B743-4FD6-97BF-5C76541B4AE9}"] = new[] { "使用画图编辑", "使用 Microsoft 画图进行编辑", "Edit with Paint", "在画图中编辑" },
        ["{BFE0E2A4-C70C-4AD7-AC3D-10D1ECEBB5B4}"] = new[] { "使用照片查看器进行编辑", "使用照片编辑", "Edit with Photos" },
        ["{504D69C0-CB52-48DF-B5B5-7161829FABC8}"] = new[] { "使用小米互传发送" },
        ["{976D43D8-907F-46AF-B47F-07084C71A2F0}"] = new[] { "使用小米互传发送" },
        ["{2A535B11-6CFC-4E85-A75F-0E397B1584CF}"] = new[] { "通过网易邮箱大师发送", "网易邮箱大师" },
        ["{AF9B72B5-F4E4-44B0-A3D9-B55B748EFE90}"] = new[] { "File Converter" },
        ["{DBDED57A-CA8E-4C07-8691-3F66147DB794}"] = new[] { "PDF转换/拆分/合并", "转换为PDF格式" },
        ["{E72AC5B2-9E7A-466D-99B0-ACD79476BBEE}"] = new[] { "图片转换" },
        ["{535EE511-ACE7-4844-B3D1-8A5E88CE3900}"] = new[] { "PixPin" },
    };

    private static readonly Dictionary<string, string> KnownMsixVerbLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OpenTerminalHere"] = "在终端中打开",
        ["OpenInNotepad"] = "在记事本中编辑",
        ["EditInPaint"] = "使用画图编辑",
        ["EditInPhotos"] = "使用照片编辑",
        ["EditInClipchamp"] = "使用 Clipchamp 编辑",
        ["CMiDropContextMenuExt"] = "使用小米互传发送",
    };

    private static readonly HashSet<string> SystemCriticalVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "edit", "print", "printto", "explore", "find",
        "opennewwindow", "opennewprocess", "opennewtab", "copyaspath",
        "runas", "runasuser",
    };

    private static readonly HashSet<string> ExplorerInternalVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "view", "arrange", "groupby", "refresh", "paste", "pastelnk", "undo",
        "cut", "copy", "link", "delete", "rename", "properties", "customize",
    };

    public static string? ResolveStandardVerb(string? verbName) =>
        !string.IsNullOrWhiteSpace(verbName) && StandardVerbs.TryGetValue(verbName, out var label)
            ? label
            : null;

    public static string? ResolveKnownClsid(string? clsid)
    {
        var norm = MenuEntry.NormalizeClsid(clsid);
        return norm is not null && KnownClsidLabels.TryGetValue(norm, out var label)
            ? label
            : null;
    }

    public static IReadOnlyList<string> GetClsidAliases(string? clsid)
    {
        var norm = MenuEntry.NormalizeClsid(clsid);
        return norm is not null && ClsidAliases.TryGetValue(norm, out var aliases)
            ? aliases
            : Array.Empty<string>();
    }

    public static string? ResolveMsixVerbLabel(string? verbId) =>
        !string.IsNullOrWhiteSpace(verbId) && KnownMsixVerbLabels.TryGetValue(verbId, out var label)
            ? label
            : null;

    public static bool IsSystemCriticalVerb(string? verbName) =>
        !string.IsNullOrWhiteSpace(verbName) && SystemCriticalVerbs.Contains(verbName);

    public static bool IsExplorerInternalVerb(string? canonicalVerb) =>
        !string.IsNullOrWhiteSpace(canonicalVerb) && ExplorerInternalVerbs.Contains(canonicalVerb);
}
