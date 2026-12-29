using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// Opt-in disclosure button (<c>Type="Disclosure"</c>) that exposes an AT-SPI/UIA
/// <see cref="IExpandCollapseProvider"/> backed strictly by its bound
/// <see cref="IsExpanded"/> state. Ordinary action buttons remain unchanged.
/// </summary>
public sealed class CuiDisclosureButton : Button
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<CuiDisclosureButton, bool>(nameof(IsExpanded));

    protected override Type StyleKeyOverride => typeof(Button);

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    private void InvokeDisclosureClick() => OnClick();

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer : ButtonAutomationPeer, IExpandCollapseProvider
    {
        private readonly CuiDisclosureButton _owner;

        public Peer(CuiDisclosureButton owner) : base(owner)
        {
            _owner = owner;
            owner.PropertyChanged += OnOwnerPropertyChanged;
        }

        public ExpandCollapseState ExpandCollapseState => ToState(_owner.IsExpanded);
        public bool ShowsMenu => false;

        public void Expand() => InvokeOnce(wantExpanded: true);

        public void Collapse() => InvokeOnce(wantExpanded: false);

        private void InvokeOnce(bool wantExpanded)
        {
            // Never spoof IsExpanded directly; invoke the existing button command
            // once only when the owner is live, attached, visible, enabled, and
            // its actual state differs from the requested state.
            if (!_owner.IsEffectivelyEnabled || !_owner.IsEffectivelyVisible
                || !_owner.IsAttachedToVisualTree() || _owner.IsExpanded == wantExpanded)
                return;
            _owner.InvokeDisclosureClick();
        }

        private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == IsExpandedProperty)
            {
                RaisePropertyChangedEvent(
                    ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    ToState(change.GetOldValue<bool>()),
                    ToState(change.GetNewValue<bool>()));
            }
        }

        private static ExpandCollapseState ToState(bool expanded) =>
            expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
    }
}
