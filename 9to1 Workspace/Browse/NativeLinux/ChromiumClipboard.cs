using System.Text.Json;

namespace HavenOS.Apps.Browse;

internal sealed record ChromiumSelection(string Text, bool Editable);
internal sealed record ChromiumPaste(string? Text, string? Png);

/// <summary>Page-side selection inspection for the host clipboard bridge. Headless
/// Chromium has no system clipboard bridge, so explicit user copy/cut/paste gestures
/// are translated between the Avalonia clipboard and the focused document here.
/// Expressions are bounded and return only the selected text and whether it can be
/// deleted by a cut; no page content is logged or stored.</summary>
internal static class ChromiumClipboard
{
    internal const int MaxTextCharacters = 500_000;

    // Resolve focus inside open shadow trees and accessible subframes. A
    // cross-origin child is never read or substituted with its parent.
    internal const string FocusExpression = """
        (() => {
          let doc = document, target = doc.activeElement;
          for (let i = 0; target && i < 32; ++i) {
            if (target.shadowRoot?.activeElement) { target = target.shadowRoot.activeElement; continue; }
            if (target.localName !== 'iframe' && target.localName !== 'frame') return target;
            doc = target.contentDocument;
            if (!doc) return null;
            target = doc.activeElement;
          }
          return null;
        })()
        """;

    // CDP holds the precise element as an ephemeral object handle. Values passed
    // to this function are serialised arguments, never interpolated page code.
    internal const string EditFunction = """
        function(action, value, png) {
          const active = this, doc = active.ownerDocument, win = doc.defaultView;
          // The host owns OS focus. Off-screen engines can report hasFocus()
          // false even on a visible active page. Recheck the focused node and
          // the complete accessible frame chain on every step.
          const focused = () => {
            if (!active.isConnected || doc.visibilityState !== 'visible' ||
                active.getRootNode().activeElement !== active) return false;
            let current = active;
            for (let i = 0; i < 32; ++i) {
              const root = current.getRootNode();
              if (root.activeElement !== current) return false;
              if (root.host) { current = root.host; continue; }
              const frame = root.defaultView?.frameElement;
              if (!frame) return root === document;
              current = frame;
            }
            return false;
          };
          if (!focused() || !['copy', 'cut', 'paste', 'select', 'delete'].includes(action)) return false;
          const field = active.localName === 'textarea' || active.localName === 'input';
          const editable = field ? !active.readOnly && !active.disabled :
            (active.isContentEditable || doc.designMode === 'on');
          const selected = () => {
            if (field) {
              if (active.type === 'password' || typeof active.selectionStart !== 'number') return '';
              return active.value.substring(active.selectionStart, active.selectionEnd);
            }
            return (active.getRootNode().getSelection?.() || win.getSelection())?.toString() || '';
          };
          if (action === 'select') {
            if (field && active.select) { active.select(); return true; }
            return doc.execCommand('selectAll');
          }
          if (action === 'delete') {
            if (!editable || !value || selected() !== value || !focused()) return false;
            return doc.execCommand('delete');
          }
          if (field && active.type === 'password' && action !== 'paste') return false;
          const transfer = new win.DataTransfer();
          if (action === 'paste') {
            if (value) transfer.setData('text/plain', value);
            if (png) {
              const bytes = win.atob(png);
              const raw = new Uint8Array(bytes.length);
              for (let i = 0; i < bytes.length; ++i) raw[i] = bytes.charCodeAt(i);
              transfer.items.add(new win.File([raw], 'clipboard.png', {type:'image/png'}));
            }
          }
          const event = new win.ClipboardEvent(action, {
            bubbles:true, cancelable:true, composed:true, clipboardData:transfer
          });
          const proceed = active.dispatchEvent(event);
          if (action === 'paste') {
            if (!proceed) return true;
            if (!editable || !focused()) return false;
            if (png && !field) return doc.execCommand('insertImage', false, 'data:image/png;base64,' + png);
            if (!value) return false;
            if (!active.dispatchEvent(new win.InputEvent('beforeinput', {
              inputType:'insertFromPaste', data:value, bubbles:true, composed:true, cancelable:true
            }))) return true;
            return focused() && doc.execCommand('insertText', false, value);
          }
          const text = proceed ? selected() : transfer.getData('text/plain');
          if (!text || text.length > 500000) return false;
          return {text, editable: proceed && editable && focused()};
        }
        """;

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
        return text.Length <= MaxTextCharacters ? new ChromiumSelection(text, editable) : null;
    }
}
