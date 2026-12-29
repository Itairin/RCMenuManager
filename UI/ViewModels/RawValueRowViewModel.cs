using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.UI.ViewModels;

/// <summary>Editable row in the Raw Registry Values table inside the inspector.</summary>
public partial class RawValueRowViewModel : ObservableObject
{
    public string Name { get; }
    public string DisplayName { get; }
    public RegistryValueKind Kind { get; }
    public string KindText { get; }

    [ObservableProperty]
    private string _editableValue;

    public RawValueRowViewModel(RegistryRawValue raw)
    {
        Name = raw.Name;
        DisplayName = raw.DisplayName;
        Kind = raw.Kind;
        KindText = raw.KindText;
        _editableValue = raw.Kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => raw.Value as string ?? string.Empty,
            RegistryValueKind.DWord when raw.Value is int i => unchecked((uint)i).ToString(),
            RegistryValueKind.DWord when raw.Value is uint u => u.ToString(),
            RegistryValueKind.QWord when raw.Value is long l => unchecked((ulong)l).ToString(),
            RegistryValueKind.QWord when raw.Value is ulong ul => ul.ToString(),
            _ => raw.DisplayValue,
        };
    }
}
