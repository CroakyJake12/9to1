using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private HavenKeyboardLayout? _keymapReview;

    private void CancelKeymapReview()
    {
        _keymapReview = null;
        _bindings.Set("ShortcutReview", false);
        _bindings.Set("ShortcutEditing", true);
        _bindings.Set("ShortcutReviewRows", Array.Empty<Dictionary<string, object?>>());
    }

    private async Task TransferKeymapAsync(string command, HavenLayoutPreferences<HavenKeyboardLayout> store,
        HavenLayoutPreferences<HavenKeyboardLayout>.Snapshot before, Func<bool> current, CancellationToken token)
    {
        if (command == "Shortcut.Accept")
        {
            if (_keymapReview == null) return;
            var receipt = await store.SaveAsync(before, _keymapReview, token);
            if (!current()) return;
            if (receipt.Saved) ShowShortcutChoices(SelectedShortcut?.Command);
            ShortcutFeedback(receipt.Saved ? "Shortcuts updated." : receipt.Message ?? "Could not save the keymap.");
            return;
        }

        // Only portable Haven commands are transferable. Automation references stay with the profile.
        var local = before.Value.Bindings.Where(item => HavenKeyboardLayout.TryAutomation(item.Command, out _)).ToArray();
        var portable = new HavenKeyboardLayout(before.Value.Bindings.Except(local).ToArray());
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        var type = new FilePickerFileType("Haven keymap") { Patterns = ["*.json"] };
        var json = new JsonSerializerOptions
        {
            MaxDepth = 6, WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        if (command == "Shortcut.Export")
        {
            if (picker?.CanSave != true) { ShortcutFeedback("This window cannot save files."); return; }
            using var file = await picker.SaveFilePickerAsync(new()
            {
                Title = "Export Haven shortcuts", SuggestedFileName = "Haven-keymap.json", ShowOverwritePrompt = true,
                FileTypeChoices = [type], DefaultExtension = "json"
            });
            if (file == null || !current() || !await IsAdmittedAsync(token) || !current()) return;
            await using (var output = await file.OpenWriteAsync())
            {
                if (output.CanSeek) output.SetLength(0);
                await JsonSerializer.SerializeAsync(output, portable, json, token);
                await output.FlushAsync(token);
            }
            if (current()) ShortcutFeedback("Exported Haven shortcuts. Automation shortcuts stay in this profile.");
            return;
        }

        HavenKeyboardLayout? proposed;
        if (command == "Shortcut.ResetAll") proposed = HavenKeyboardLayout.Default("Ctrl+Shift+A");
        else
        {
            if (picker?.CanOpen != true) { ShortcutFeedback("This window cannot open files."); return; }
            var picked = await picker.OpenFilePickerAsync(new()
            {
                Title = "Import Haven shortcuts", FileTypeFilter = [type], AllowMultiple = false
            });
            using var file = picked.FirstOrDefault();
            if (file == null || !current() || !await IsAdmittedAsync(token) || !current()) return;
            await using var input = await file.OpenReadAsync();
            var bytes = new byte[262145];
            var count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: token);
            if (!current()) return;
            if (count == bytes.Length) { ShortcutFeedback("Choose a keymap smaller than 256 KiB."); return; }
            try { proposed = JsonSerializer.Deserialize<HavenKeyboardLayout>(bytes.AsSpan(0, count), json); }
            catch (JsonException) { proposed = null; }
        }
        if (proposed == null || !proposed.IsValid() ||
            proposed.Bindings.Any(item => HavenKeyboardLayout.TryAutomation(item.Command, out _)))
        {
            ShortcutFeedback("Check for unknown actions, reserved keys, duplicate shortcuts or invalid JSON.");
            return;
        }
        var next = new HavenKeyboardLayout([.. proposed.Bindings, .. local]);
        if (!next.IsValid())
        {
            ShortcutFeedback("These shortcuts conflict with a saved automation. Change its keys first.");
            return;
        }
        var rows = new List<Dictionary<string, object?>>();
        foreach (var action in HavenKeyboardLayout.Actions)
        {
            var old = portable.Bindings.FirstOrDefault(item => item.Command == action.Command);
            var updated = proposed.Bindings.FirstOrDefault(item => item.Command == action.Command);
            if (old == updated) continue;
            rows.Add(new()
            {
                ["Key"] = action.Command, ["Label"] = action.Label,
                ["Change"] = $"{Chord(old)} → {Chord(updated)}"
            });
        }
        if (rows.Count == 0) { ShortcutFeedback("The shortcuts already match."); return; }
        _keymapReview = next;
        _bindings.Set("ShortcutReviewRows", rows.ToArray());
        _bindings.Set("ShortcutEditing", false);
        _bindings.Set("ShortcutReview", true);
        ShortcutFeedback("");

        static string Chord(HavenShortcut? item) => item == null ? "Unassigned" :
            item.Enabled ? item.Gesture : item.Gesture + " (off)";
    }
}
