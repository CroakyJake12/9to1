using System.Text.Json;

namespace HavenOS.Apps.Browse;

internal sealed record ChromiumSelection(string Text, bool Editable);
internal sealed record ChromiumPaste(string? Text, string? Png);
internal readonly record struct ChromiumSelectionObservation(ChromiumSelection? Selection, bool Unavailable);

// A presentation disposition, not a receipt asserting that the page accepted an edit.
internal enum ChromiumClipboardPresentation { Skip, TargetUnavailable, SelectionUnavailable, Observe }

/// <summary>Page-side selection inspection for the host clipboard bridge. Headless
/// Chromium and Firefox have no system clipboard bridge, so explicit user copy/cut/paste gestures
/// are translated between the Avalonia clipboard and the focused document here.
/// Expressions are bounded and return only the selected text and whether it can be
/// deleted by a cut; no page content is logged or stored.</summary>
internal static class ChromiumClipboard
{
    internal const int MaxTextCharacters = 500_000;

    // Both engines start the same explicit native keyboard gesture. Their own
    // input queues still order it with the original tab's actual key events.
    internal static bool TryGetGesture(ChromiumKeyArgs args, out ChromiumContextAction action)
    {
        action = default;
        if (args.Type != "keyDown") return false;
        if (args.Modifiers == 2 && args.Key == "c") { action = ChromiumContextAction.Copy; return true; }
        if (args.Modifiers == 2 && args.Key == "x") { action = ChromiumContextAction.Cut; return true; }
        if ((args.Modifiers == 2 || args.Modifiers == 10) && args.Key == "v") { action = ChromiumContextAction.Paste; return true; }
        if (args.Modifiers == 2 && args.Key == "Insert") { action = ChromiumContextAction.Copy; return true; }
        if (args.Modifiers == 8 && args.Key == "Insert") { action = ChromiumContextAction.Paste; return true; }
        return false;
    }

    // Called only inside the original engine's retained native gesture, after it
    // resolves its precise document node. No queue, handle, transport or clipboard
    // capability is created here. The supplied current check observes the actual
    // surface focus epoch and document generation; the original engine also checks
    // before executing an edit against its own retained node. The page function
    // below rechecks the accessible frame/node and current selection on each edit.
    internal static async Task<ChromiumClipboardPresentation> RunOriginalGestureAsync(
        ChromiumContextAction action, ChromiumEngineSurface surface, long focus, bool plainOnly,
        Func<Task<bool>> current,
        Func<bool, Task<ChromiumSelectionObservation>> readSelection,
        Func<string, string?, string?, Task> edit)
    {
        if (!await current().ConfigureAwait(false)) return ChromiumClipboardPresentation.TargetUnavailable;
        switch (action)
        {
            case ChromiumContextAction.Copy:
            case ChromiumContextAction.Cut:
                var cut = action == ChromiumContextAction.Cut;
                var observation = await readSelection(cut).ConfigureAwait(false);
                if (observation.Unavailable || !await current().ConfigureAwait(false))
                    return ChromiumClipboardPresentation.SelectionUnavailable;
                if (observation.Selection is not { } selection || selection.Text.Length is 0 or > MaxTextCharacters)
                    return ChromiumClipboardPresentation.Skip;

                // Only successful publication to the real, still-focused OS clipboard
                // permits a later deletion. The edit function also compares the exact
                // selected text, so a changed selection/node cannot become a cut.
                var copied = await surface.TryWriteClipboardTextAsync(selection.Text, focus).ConfigureAwait(false);
                if (copied && cut && selection.Editable && await current().ConfigureAwait(false))
                    await edit("delete", selection.Text, null).ConfigureAwait(false);
                return ChromiumClipboardPresentation.Observe;

            case ChromiumContextAction.Paste:
                var data = await surface.ReadClipboardGestureAsync(plainOnly, focus).ConfigureAwait(false);
                // The host read can await a transfer or regenerate image bytes. Recheck
                // the original generation/focus before any payload goes to the page.
                if (data is not null && await current().ConfigureAwait(false))
                    await edit("paste", data.Text, data.Png).ConfigureAwait(false);
                return ChromiumClipboardPresentation.Observe;

            case ChromiumContextAction.SelectAll:
                await edit("select", null, null).ConfigureAwait(false);
                return ChromiumClipboardPresentation.Observe;

            default:
                return ChromiumClipboardPresentation.Skip;
        }
    }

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

    // CDP/BiDi holds the precise element as an ephemeral object/reference handle.
    // Values passed to this function are serialised arguments, never interpolated
    // page code. If an engine ignored the clipboardData option, attach the same
    // bounded transfer before dispatch. A cancelled paste belongs to the page.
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
            bubbles:true, cancelable:true, composed:true, clipboardData:transfer,
            ...(action === 'paste' && value ? {dataType:'text/plain', data:value} : {})
          });
          // Gecko can create its own event transfer. Populate the actual native object
          // so web components listening in the page realm can also see the formats.
          const carried = event.clipboardData;
          if (carried && carried !== transfer && action === 'paste') {
            if (value && !carried.getData('text/plain')) carried.setData('text/plain', value);
            if (png && !carried.files.length && transfer.files.length) carried.items.add(transfer.files[0]);
          }
          const proceed = active.dispatchEvent(event);
          if (action === 'paste') {
            if (!proceed) return true;
            if (!editable || !focused()) return false;
            if (png && !field) {
              if (active.contentEditable === 'plaintext-only') return false;
              const dataUrl = 'data:image/png;base64,' + png;
              if (doc.execCommand('insertImage', false, dataUrl)) return true;
              const selection = (active.getRootNode().getSelection?.() || win.getSelection());
              if (!selection || selection.rangeCount !== 1 || !focused() || !active.isContentEditable) return false;
              const range = selection.getRangeAt(0);
              if (!range.collapsed || !active.contains(range.startContainer)) return false;
              if (!active.dispatchEvent(new win.InputEvent('beforeinput', {
                inputType:'insertFromPaste', dataTransfer:transfer, bubbles:true, composed:true, cancelable:true
              }))) return true;
              if (!focused() || !active.isContentEditable || selection.rangeCount !== 1 ||
                  selection.getRangeAt(0) !== range || !range.collapsed ||
                  !active.contains(range.startContainer)) return false;
              const image = doc.createElement('img');
              image.src = dataUrl;
              image.alt = '';
              range.insertNode(image);
              range.setStartAfter(image);
              range.collapse(true);
              selection.removeAllRanges();
              selection.addRange(range);
              try {
                active.dispatchEvent(new win.InputEvent('input', {
                  inputType:'insertFromPaste', data:null, bubbles:true, composed:true
                }));
              } catch (e) {}
              return true;
            }
            if (!value) return false;
            if (!active.dispatchEvent(new win.InputEvent('beforeinput', {
              inputType:'insertFromPaste', data:value, bubbles:true, composed:true, cancelable:true
            }))) return true;
            return focused() && doc.execCommand('insertText', false, value);
          }
          const text = proceed ? selected() : carried?.getData('text/plain');
          if (!text || text.length > 500000) return false;
          return {text, editable: proceed && editable && focused()};
        }
        """;

    internal static ChromiumSelection? ParseSelection(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("result", out var remote) ||
            remote.ValueKind != JsonValueKind.Object ||
            !remote.TryGetProperty("value", out var value))
            return null;
        return ParseSelectionValue(value);
    }

    // CDP returns the object directly; BiDi transports the same object as a JSON
    // string. Only an actual bounded selected string and exact boolean editability
    // can be used by the common gesture; no other page-provided data is accepted.
    internal static ChromiumSelection? ParseSelectionValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var text = value.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String
            ? textElement.GetString()
            : null;
        if (string.IsNullOrEmpty(text)) return new ChromiumSelection(string.Empty, false);
        var editable = value.TryGetProperty("editable", out var editableElement) &&
            editableElement.ValueKind == JsonValueKind.True;
        return text.Length <= MaxTextCharacters ? new ChromiumSelection(text, editable) : null;
    }
}
