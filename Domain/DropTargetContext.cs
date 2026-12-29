using System.IO;

namespace RCMenuManager.Domain;

public enum DropTargetKind
{
    File,
    Folder,
    FolderBackground,
    Drive,
}

/// <summary>
/// Represents a concrete file, folder, or drive dropped onto the app.
/// Drives live Explorer menu inspection against that exact object while keeping
/// edits explicitly tied to the class-wide scope.
/// </summary>
public sealed record DropTargetContext(string Path, DropTargetKind Kind, ScopeDefinition Scope)
{
    public string KindText => Kind switch
    {
        DropTargetKind.Drive => "驱动器",
        DropTargetKind.Folder => "文件夹",
        DropTargetKind.FolderBackground => "文件夹空白处",
        _ => "文件",
    };

    public string Label => Kind switch
    {
        DropTargetKind.Drive => Path,
        DropTargetKind.Folder or DropTargetKind.FolderBackground =>
            string.IsNullOrEmpty(System.IO.Path.GetFileName(Path)) ? Path : System.IO.Path.GetFileName(Path),
        _ => System.IO.Path.GetFileName(Path),
    };

    public string EffectNote => Kind switch
    {
        DropTargetKind.Drive =>
            "菜单按此驱动器实时读取；修改写入 Drive / Folder 类作用域，对所有同类驱动器生效。",
        DropTargetKind.Folder =>
            "菜单按此文件夹实时读取；修改写入 Directory / Folder 类作用域，对所有文件夹生效。",
        DropTargetKind.FolderBackground =>
            "菜单按此文件夹空白处实时读取；修改写入 Directory\\Background 类作用域，对所有文件夹空白处生效。",
        _ =>
            $"菜单按此文件实时读取；修改写入 {Scope.DisplayName} 对应类作用域，对所有同类文件生效。",
    };
}
