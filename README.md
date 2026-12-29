# RCMenuManager v1.0

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6.svg)](#)

> Windows 右键菜单全能可视化管理器（单文件便携版）—— 覆盖经典注册表菜单、COM 外壳扩展、Win11 MSIX/UWP 菜单、「新建 (ShellNew)」与「发送到 (SendTo)」。

RCMenuManager v1.0 基于全新重构的四层架构（`Domain` / `Infrastructure` / `Core` / `UI`）构建，彻底破除历史版本对「疑难杂症」菜单项（COM `shellex`、Win11 新式 MSIX `IExplorerCommand`、`HideBasedOnVelocityId`、前导空格键名、`{GUID}` 键名、TrustedInstaller 受保护项等）无法识别或无法管理的限制。

## 核心特性

### 全量作用域与实际内容管理（9 大作用域）
- **所有文件 (`*`)**（含 `AllFilesystemObjects` 继承）
- **文件夹 (`Directory`)**（含 `Folder`、`AllFilesystemObjects` 继承）
- **文件夹空白处 (`Directory\Background`)**
- **桌面空白处 (`Desktop`)**（含 `DesktopBackground` 与继承的 `Directory\Background`）
- **驱动器 (`Drive`)**（含 `Folder`、`AllFilesystemObjects` 继承）
- **文件与文件夹 (`AllFilesystemObjects`)**
- **任意扩展名 (`.ext`)**（完整 7 级 `shell` 与 `shellex` 继承链 + MSIX `.ext` / `*`）
- **新建菜单 (`ShellNew`)**（支持 `.ext\ShellNew`、嵌套 `.ext\<ProgID>\ShellNew`、`<ProgID>\ShellNew` 与禁用 `-ShellNew`，可增删改启停）
- **发送到菜单 (`SendTo`)**（基于纯 COM `IShellLinkW`，支持新建/编辑/隐藏启停/删除快捷方式）

### 破除「疑难杂症」管理难题
- **COM 外壳扩展 (`shellex\ContextMenuHandlers`)**：完整识别激活与禁用状态（含前导空格键名、`{GUID}` 键名、`-ContextMenuHandlers`、`-{CLSID}`），支持**免提权 HKCU 全局屏蔽**、**单作用域禁启**与**带备份删除**
- **Win11 MSIX / 稀疏包 `IExplorerCommand`**：解析 `AppxManifest.xml` 与 `PackagedCom`，全部纳入统一列表与 Win11 管理窗口，支持**免提权 HKCU 一键屏蔽/恢复**
- **真实屏蔽列表**：修正为 Windows 真实路径 `HKCU/HKLM\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked`，并解析 CLSID 友好名、DLL 与包名
- **顽固隐藏标记与覆盖追踪**：禁用同时写入 `LegacyDisable` + `ProgrammaticAccessOnly`；启用自动清除两者并将 `HideBasedOnVelocityId` 转为 `ShowBasedOnVelocityId`；多处同名项显示 `ShadowedLocations` 覆盖提醒
- **TrustedInstaller 受保护键**：管理员模式下可选接管所有权并授权 `Administrators` 完全控制（写入前自动备份）
- **全部注册表键值编辑器**：详情栏内可直接查看、新增、修改、删除目标键的任意原始键值（`REG_SZ` / `REG_EXPAND_SZ` / `REG_DWORD` / `REG_QWORD` / `REG_MULTI_SZ` / `REG_BINARY`）
- **真实菜单精准对齐**：通过 `IContextMenu::GetCommandString(GCS_VERBW)`、direct CLSID、别名与品牌词对齐资源管理器实际菜单，不再被重名项误导

### 拖入自动识别 & 单文件分发
- 拖入任意文件 / 文件夹 / 驱动器即可按真实对象读取 Explorer 右键菜单；文件夹支持一键切换「文件夹本身 / 文件夹空白处」
- 支持 `ChangeWindowMessageFilterEx` 提权拖放，同时提供工具栏「识别文件 / 识别文件夹」选择器
- **零 `reg.exe` 依赖**：内置纯 C# Windows Registry Editor v5.00 (`RegFileCodec`) UTF-16 LE 导出与精确回滚导入
- 单实例保护 + UAC 提权续做（`--resume`）+ 崩溃日志与友好错误提示
- 内置推荐预设（`presets.json` 嵌入程序集）+ 异步图标选择器 + 列表搜索（`Ctrl+F`）与 5 类筛选标签

## 架构概览

```
RCMenuManager/
├── Domain/            # 零 UI/Win32 耦合领域模型（RegistryLocation / MenuEntry / ScopeDefinition 等）
├── Infrastructure/    # Registry(含 RegFileCodec & ACL) / Shell(IContextMenu/IShellLinkW/MUI/Icon) / Storage / Platform
├── Core/              # Scopes(9 作用域解析) / Discovery(5 大扫描器+对齐器) / Management(事务/CRUD/Win11/预设) / Preview
├── UI/                # ViewModels(模块化 MVVM) / Views(Controls & Dialogs) / Converters
├── Resources/         # Styles.xaml / 嵌入 presets.json / 图标资源
└── Tests/             # xUnit 单元测试 + UI 加载/绑定校验 + 真实注册表与实时 Shell 菜单集成测试
```

## 构建、测试与发布

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（Windows x64）：

```powershell
# 构建 Debug / Release（零警告零错误）
dotnet build RCMenuManager.sln -c Debug
dotnet build RCMenuManager.sln -c Release

# 运行全部测试
dotnet test Tests/RCMenuManager.Tests.csproj -c Debug

# 发布单文件便携版（唯一产物：publish\portable\RCMenuManager.exe）
dotnet publish RCMenuManager.csproj -p:PublishProfile=portable-win-x64
```

> 单文件便携版自包含 .NET 10 运行时与内置预设库，复制到任意目录即可双击运行；配置、备份与日志统一存储在 `%LocalAppData%\RCMenuManager\`。

## 许可证

[MIT](LICENSE)
