using System.Text.Json;

namespace HavenOS.Apps.Browse;

internal sealed record ChromiumSelection(string Text, bool Editable);

/// <summary>Page-side selection inspection for the host clipboard bridge. Headless
/// Chromium has no system clipboard bridge, so explicit user copy/cut/paste gestures
/// are translated between the Avalonia clipboard and the focused document here.
/// Expressions are bounded and return only the selected text and whether it can be
/// deleted by a cut; no page content is logged or stored.</summary>
internal static class ChromiumClipboard
{
    internal const int MaxTextCharacters = 500_000;

    internal const string ReadSelectionScript = """
        (() => {
          const limit = 500000;
          const clip = s => !s ? '' : (s.length > limit ? s.slice(0, limit) : s);
          const active = document.activeElement;
          if (active) {
            const tag = active.tagName;
            if (tag === 'INPUT' || tag === 'TEXTAREA') {
              try {
                if (typeof active.selectionStart === 'number' &&
                    typeof active.selectionEnd === 'number' &&
                    active.selectionEnd > active.selectionStart) {
                  const slice = active.value.substring(active.selectionStart, active.selectionEnd);
                  if (slice) return { text: clip(slice), editable: true };
                }
              } catch (e) {}
            }
          }
          const sel = window.getSelection ? window.getSelection() : null;
          if (sel && !sel.isCollapsed) {
            const text = clip(sel.toString());
            if (text) {
              let editable = false;
              try {
                editable = document.designMode === 'on' ||
                  !!(active && active.isContentEditable === true) ||
                  !!(sel.anchorNode && (sel.anchorNode.isContentEditable === true ||
                    (sel.anchorNode.parentElement && sel.anchorNode.parentElement.isContentEditable === true)));
              } catch (e) {}
              return { text: text, editable: editable };
            }
          }
          return { text: '', editable: false };
        })()
        """;

    internal const string DeleteSelectionScript = """
        (() => {
          const active = document.activeElement;
          if (active) {
            const tag = active.tagName;
            if (tag === 'INPUT' || tag === 'TEXTAREA') {
              try {
                if (typeof active.selectionStart === 'number' &&
                    typeof active.selectionEnd === 'number' &&
                    active.selectionEnd > active.selectionStart) {
                  active.setRangeText('', active.selectionStart, active.selectionEnd, 'end');
                  try {
                    active.dispatchEvent(new InputEvent('input', {
                      bubbles: true, inputType: 'deleteByCut', data: null
                    }));
                  } catch (e) {
                    active.dispatchEvent(new Event('input', { bubbles: true }));
                  }
                  return true;
                }
              } catch (e) {}
            }
          }
          try { return !!(document.execCommand && document.execCommand('delete')); } catch (e) { return false; }
        })()
        """;

    internal const string SelectAllScript = """
        (() => {
          try { return !!(document.execCommand && document.execCommand('selectAll')); } catch (e) { return false; }
        })()
        """;

    internal static string Bound(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= MaxTextCharacters ? text : text[..MaxTextCharacters];
    }

    internal static ChromiumSelection? ParseSelection(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("result", out var remote) ||
            remote.ValueKind != JsonValueKind.Object ||
            !remote.TryGetProperty("value", out var value) ||
            value.ValueKind != JsonValueKind.Object)
            return null;
        var text = value.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String
            ? textElement.GetString()
            : null;
        if (string.IsNullOrEmpty(text)) return new ChromiumSelection(string.Empty, false);
        var editable = value.TryGetProperty("editable", out var editableElement) &&
            editableElement.ValueKind == JsonValueKind.True;
        return new ChromiumSelection(Bound(text), editable);
    }
}
