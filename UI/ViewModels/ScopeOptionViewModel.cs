using RCMenuManager.Domain;

namespace RCMenuManager.UI.ViewModels;

public sealed class ScopeOptionViewModel
{
    public string Label { get; }
    public ScopeDefinition Scope { get; }

    public ScopeOptionViewModel(string label, ScopeDefinition scope)
    {
        Label = label;
        Scope = scope;
    }

    public override string ToString() => Label;
}
