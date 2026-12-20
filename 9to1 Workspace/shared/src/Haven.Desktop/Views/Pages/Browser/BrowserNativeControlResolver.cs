using Avalonia.Controls;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Browser;

/// <summary>
/// Narrow opt-in native-control registry for Browser Haven.UI hosts. The
/// existing Browser web surface keeps its own resolver; the contextual-agent
/// composer host registers the single shared CUI composer view here. Normal
/// Haven elements never resolve through this bridge.
/// </summary>
internal sealed class BrowserNativeControlResolver : IHavenNativeControlRegistrar
{
    private readonly IHavenAvaloniaNativeControlResolver _fallback;
    private readonly Dictionary<HavenElement, Control> _controls = [];

    public BrowserNativeControlResolver(IHavenAvaloniaNativeControlResolver fallback)
    {
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    public void Register(HavenElement element, Control control)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(control);
        if (!_controls.TryAdd(element, control))
            throw new InvalidOperationException("This Browser native host is already registered.");
    }

    public void Unregister(HavenElement element, Control original)
    {
        if (!_controls.TryGetValue(element, out var current)) return;
        if (!ReferenceEquals(current, original))
            throw new InvalidOperationException("The original Browser native control was replaced.");
        _controls.Remove(element);
    }

    public bool TryCreate(HavenElement element, out Control? control)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_controls.TryGetValue(element, out var registered))
        {
            control = registered;
            return true;
        }
        return _fallback.TryCreate(element, out control);
    }
}
