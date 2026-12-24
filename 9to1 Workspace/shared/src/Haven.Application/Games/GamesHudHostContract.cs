using System.Xml;
using System.Xml.Linq;

namespace Haven.Application.Games;

/// <summary>A truthful refusal from the HUD event-wiring contract. An unknown
/// button, unsupported event, missing target component/method or invalid CUI is
/// never treated as a wired event.</summary>
public sealed class GamesHudWiringException : Exception
{
    public GamesHudWiringException(string code, string message) : base(message) { Code = code; }
    public GamesHudWiringException(string code, string message, Exception inner) : base(message, inner) { Code = code; }
    public string Code { get; }
}

/// <summary>Explicit HUD event-wiring contract for protocol 1. It reads the
/// authored CUI document, resolves a button id + Clicked event to a declared C#
/// component method and refuses unknown/unqualified wiring. It does not render
/// the CUI HUD, invoke the C# method or claim UE6 editor/Play behaviour.</summary>
public static class GamesHudHostContract
{
    public const string ClickedEvent = "Clicked";
    private const int MaximumButtons = 128;
    private const int MaximumBindings = 64;

    /// <summary>Reads Button ids/content from the authored CUI document. This is
    /// structural validation of the CUI element names, not a CUI layout parse.</summary>
    public static IReadOnlyDictionary<string, string> ReadButtons(string cuiText)
    {
        if (string.IsNullOrWhiteSpace(cuiText))
            throw new GamesHudWiringException("invalid_cui", "The HUD CUI document is empty.");
        XDocument document;
        try { document = XDocument.Parse(cuiText, LoadOptions.None); }
        catch (XmlException error)
        {
            throw new GamesHudWiringException("invalid_cui", "The HUD CUI document is not valid XML: " + error.Message, error);
        }
        var root = document.Root;
        if (root is null || root.Name.LocalName != "Cui")
            throw new GamesHudWiringException("invalid_cui", "The HUD CUI document must have a Cui root element.");
        var buttons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in root.Descendants().Where(element => element.Name.LocalName == "Button"))
        {
            var id = element.Attribute("id")?.Value?.Trim() ?? "";
            if (id.Length == 0 || id.Length > 128)
                throw new GamesHudWiringException("invalid_cui", "Every HUD button in the CUI document needs an id of 1 to 128 characters.");
            if (!buttons.TryAdd(id, (element.Attribute("Content")?.Value ?? id).Trim()))
                throw new GamesHudWiringException("invalid_cui", "The HUD CUI document declares button id '" + id + "' more than once.");
            if (buttons.Count > MaximumButtons)
                throw new GamesHudWiringException("invalid_cui", "The HUD CUI document exceeds the " + MaximumButtons + " button limit.");
        }
        return buttons;
    }

    /// <summary>Resolves the first HUD button binding. Retained for one-button
    /// callers; multi-button hosts use <see cref="ResolveAll"/>.</summary>
    public static GamesCanonicalHudButton Resolve(GamesCanonicalScene scene, GamesCanonicalComponent hud,
        GamesCanonicalUiRef ui, IReadOnlyDictionary<string, string> buttons) =>
        ResolveAll(scene, hud, ui, buttons)[0];

    /// <summary>Resolves every declared HUD button binding for one CUI HUD
    /// component. A binding names a source button id, event, target C# component
    /// id and target method; all must exist and the event must be Clicked.
    /// Unknown wiring fails closed. Order follows the authored binding order.</summary>
    public static IReadOnlyList<GamesCanonicalHudButton> ResolveAll(GamesCanonicalScene scene, GamesCanonicalComponent hud,
        GamesCanonicalUiRef ui, IReadOnlyDictionary<string, string> buttons)
    {
        ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(hud); ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(buttons);
        if (hud.Type != "cui" || hud.Resource is null)
            throw new GamesHudWiringException("not_cui", "Component '" + hud.Name + "' is not a CUI HUD component.");
        if (!string.Equals(hud.Resource, ui.Path, StringComparison.Ordinal))
            throw new GamesHudWiringException("ui_mismatch", "HUD component '" + hud.Name + "' does not reference the listed UI asset " + ui.Path + ".");
        if (hud.Bindings is null || hud.Bindings.Length == 0)
            throw new GamesHudWiringException("unwired", "The HUD '" + hud.Name + "' has no event wiring.");
        if (hud.Bindings.Length > MaximumBindings)
            throw new GamesHudWiringException("invalid_binding", "The HUD has more than " + MaximumBindings + " event bindings.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new List<GamesCanonicalHudButton>(hud.Bindings.Length);
        foreach (var binding in hud.Bindings)
        {
            if (binding is null || string.IsNullOrWhiteSpace(binding.SourceId) || string.IsNullOrWhiteSpace(binding.Event)
                || string.IsNullOrWhiteSpace(binding.TargetComponentId) || string.IsNullOrWhiteSpace(binding.TargetMethod)
                || binding.SourceId.Length > 128 || binding.Event.Length > 64
                || binding.TargetComponentId.Length > 64 || binding.TargetMethod.Length > 64)
                throw new GamesHudWiringException("invalid_binding", "Every HUD event binding needs a button id, event, target component and target method.");
            if (!seen.Add(binding.SourceId + "\0" + binding.Event))
                throw new GamesHudWiringException("duplicate_binding", "HUD button '" + binding.SourceId + "' has more than one " + binding.Event + " binding.");
            if (!buttons.TryGetValue(binding.SourceId, out var buttonText))
                throw new GamesHudWiringException("unknown_button", "The HUD binding refers to button '" + binding.SourceId +
                    "', which is not in the UI asset " + ui.Path + ".");
            if (!string.Equals(binding.Event, ClickedEvent, StringComparison.Ordinal))
                throw new GamesHudWiringException("unsupported_event", "HUD event '" + binding.Event +
                    "' is not supported. This host wires the Clicked event only.");
            GamesCanonicalComponent? target = null;
            foreach (var entity in scene.Entities)
                foreach (var component in entity.Components)
                    if (string.Equals(component.Id, binding.TargetComponentId, StringComparison.Ordinal))
                    { target = component; break; }
            if (target is null)
                throw new GamesHudWiringException("unknown_target", "The HUD binding target component '" +
                    binding.TargetComponentId + "' does not exist in the scene.");
            if (!string.Equals(target.Type, "csharp", StringComparison.Ordinal))
                throw new GamesHudWiringException("non_csharp_target", "The HUD binding target '" + target.Name +
                    "' is a " + target.Type + " component; only a C# component can handle a HUD event.");
            if (target.Methods is null || !target.Methods.Contains(binding.TargetMethod, StringComparer.Ordinal))
                throw new GamesHudWiringException("unknown_target_method", "C# component '" + target.Name +
                    "' does not declare method '" + binding.TargetMethod + "'.");
            if (target.Script is null)
                throw new GamesHudWiringException("missing_script", "C# component '" + target.Name + "' has no script path.");
            resolved.Add(new GamesCanonicalHudButton(ui.Id, ui.Path, binding.SourceId, buttonText,
                target.Id, target.Name, binding.TargetMethod, target.Script));
        }
        return resolved;
    }
}
