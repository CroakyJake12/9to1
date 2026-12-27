using System.Runtime.CompilerServices;
using Avalonia.Controls;
using CakeOS.Cui.Language;

namespace CakeOS.Cui.Runtime;

/// <summary>Authored identity and locations for a control that the caller already
/// owns. No control lookup, binding values, data contexts or dispatcher access.</summary>
public sealed record CuiDeclarationTrace(CuiSourceSpan Span, string Type, string? Id,
    IReadOnlyList<string> Properties, IReadOnlyList<string> Bindings, IReadOnlyList<string> Actions);

public sealed partial class CuiControlLoader
{
    private static readonly ConditionalWeakTable<Control, WeakReference<CuiControlLoader>> TraceOwners = new();
    private WeakReference<CuiControlLoader>? _traceOwner;

    private void PublishTraceOwner(Control control) =>
        TraceOwners.AddOrUpdate(control, _traceOwner ??= new(this));

    public static CuiDeclarationTrace? DescribeDeclaration(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!TraceOwners.TryGetValue(control, out var weak) || !weak.TryGetTarget(out var owner) ||
            owner._disposed || !owner._authoredControls.TryGetValue(control, out var component)) return null;
        var bindings = component.Properties.Where(pair => pair.Value is CuiBindingValue)
            .Select(pair => pair.Key + " ← " + ((CuiBindingValue)pair.Value).Path).Take(32).ToArray();
        return new(component.Span, component.Type, component.Name, component.Properties.Keys.Take(80).ToArray(),
            bindings, component.Actions.Keys.Take(32).ToArray());
    }
}
