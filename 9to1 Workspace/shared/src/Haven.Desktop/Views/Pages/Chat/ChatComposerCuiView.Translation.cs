using Haven.UI;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed class TranslationPicker(Guid conversation, IReadOnlyList<TranslationLanguage> current,
    Func<string[], Task> save)
{
    internal Guid Conversation { get; } = conversation;
    internal IReadOnlyList<TranslationLanguage> Targets { get; private set; } = current;
    internal string[] Snapshot() => Targets.Select(l => l.Code).ToArray();

    internal async Task CommitAsync(string[] codes)
    {
        var normalized = TranslationLanguage.Resolve(codes);
        if (normalized.Count != codes.Length || normalized.Count == 0) return;
        await save(codes);
        Targets = normalized;
    }
}

public sealed partial class NewChatPage
{
    private static string[]? TranslationTargetsFor(global::Haven.Core.ChatMessage message) =>
        message.Metadata.TryGetValue("translation", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object &&
        data.TryGetProperty("locale", out var language) && language.ValueKind == System.Text.Json.JsonValueKind.String &&
        language.GetString() is { } code && TranslationLanguage.All.Any(item => item.Code == code) ? [code] : null;

    private void PresentTranslation()
    {
        var source = _scene.ComposerSource;
        if (_conversation.SpaceId != SpaceRegistry.TranslateSpaceId || _conversation.Mode != Haven.Core.HavenMode.Chat)
        {
            if (source.Translation != null)
            {
                source.Translation = null;
                _scene.ComposerView.RefreshSurface();
            }
            return;
        }
        var id = _conversation.Id;
        if (source.Translation?.Conversation != id)
        {
            source.Translation = new TranslationPicker(id, TranslationLanguage.Resolve(_preferences.TranslationTargets),
                codes => RunChatOriginalAsync(() =>
                {
                    DemandOriginalChatCurrent();
                    if (id != _conversation.Id || _conversation.SpaceId != SpaceRegistry.TranslateSpaceId || _isSending)
                        throw new InvalidOperationException("Reopen the target languages for the active conversation.");
                    if (!_conversation.IsTemporary) _preferences.SetTranslationTargets(codes);
                    return Task.CompletedTask;
                }));
            _scene.ComposerView.RefreshSurface();
        }
        _scene.SetTranslationWelcome(_messages.Count == 0);
    }
}

internal sealed partial class ChatHavenScene
{
    internal void SetTranslationWelcome(bool empty)
    {
        if (empty)
        {
            var lines = EmptyState.DescendantsAndSelf().OfType<global::Haven.UI.Components.Text>().Take(2).ToArray();
            if (lines.Length >= 2)
            {
                lines[0].Content = "What would you like to translate?";
                lines[1].Content = "Choose one or more languages below.";
                lines[1].SetValue(global::Haven.UI.HavenProperties.Visibility, global::Haven.UI.HavenVisibility.Visible);
            }
        }
        if (_composerSource.Placeholder != "Type or paste text to translate")
            SetComposerPlaceholder("Type or paste text to translate");
    }
}

public sealed partial class ChatComposerBindings
{
    private static readonly string[] TargetChoices = TranslationLanguage.All.Select(language => language.Name).ToArray();
    private TranslationPicker? Picker => (_source as ChatHavenScene.HavenComposerSource)?.Translation;
    private TranslationPicker? _editingTargets;
    private string? _replaceCode;
    private int _selectedLocale;
    private string _targetStatus = "";
    private bool EditingTargets => Picker != null && ReferenceEquals(Picker, _editingTargets);
    private bool EditableTargets => Picker != null && !_source.IsSending && !_source.IsSafetyLocked;

    private bool TranslationValue(string path, out object? value)
    {
        value = path switch
        {
            "Translate.Visible" => Picker != null,
            "Translate.Targets" => Picker?.Targets ?? [],
            "Translate.Enabled" => EditableTargets,
            "Translate.Editor" => EditingTargets,
            "Translate.Remove" => EditingTargets && _replaceCode != null && Picker!.Targets.Count > 1,
            "Translate.Apply" => _replaceCode == null ? "Add target" : "Apply",
            "Translate.Choices" => TargetChoices,
            "Translate.Selected" => _selectedLocale,
            "Translate.ShowStatus" => EditingTargets && _targetStatus.Length > 0,
            "Translate.Status" => _targetStatus,
            _ => null
        };
        return value != null;
    }

    private bool SetTranslationValue(string path, object? value)
    {
        if (path != "Translate.Selected" || !EditingTargets || !EditableTargets || value is not int index ||
            index < 0 || index >= TargetChoices.Length) return false;
        _selectedLocale = index;
        _targetStatus = "";
        return true;
    }

    private bool TranslationAvailable(string command) => EditableTargets && command switch
    {
        "composer.translate-add" or "composer.translate-edit" => true,
        "composer.translate-save" or "composer.translate-cancel" => EditingTargets,
        "composer.translate-remove" => EditingTargets && _replaceCode != null && Picker!.Targets.Count > 1,
        _ => false
    };

    private async ValueTask TranslateAction(string command, object? parameter)
    {
        if (!TranslationAvailable(command) || Picker is not { } picker) return;
        _targetStatus = "";
        var codes = picker.Snapshot().ToList();
        switch (command)
        {
            case "composer.translate-add":
            case "composer.translate-edit":
                var edit = command == "composer.translate-edit";
                if (edit && (parameter is not string id || !codes.Contains(id))) return;
                _replaceCode = edit ? parameter as string : null;
                _selectedLocale = TranslationLanguage.All.ToList().FindIndex(language =>
                    _replaceCode != null ? language.Code == _replaceCode : !codes.Contains(language.Code));
                if (_selectedLocale < 0) _selectedLocale = 0;
                _editingTargets = picker;
                Refresh();
                return;
            case "composer.translate-save":
                var chosen = TranslationLanguage.All[_selectedLocale];
                if (chosen.Code != _replaceCode && codes.Contains(chosen.Code))
                {
                    _targetStatus = "That language is already selected.";
                    Refresh();
                    return;
                }
                if (_replaceCode == null) codes.Add(chosen.Code);
                else if (codes.IndexOf(_replaceCode) is var at && at >= 0) codes[at] = chosen.Code;
                else return;
                break;
            case "composer.translate-remove":
                if (_replaceCode == null || codes.Count < 2 || !codes.Remove(_replaceCode)) return;
                break;
            case "composer.translate-cancel":
                _editingTargets = null;
                Refresh();
                return;
            default: return;
        }
        try
        {
            await picker.CommitAsync(codes.ToArray());
            _editingTargets = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _targetStatus = "Couldn’t save these languages. Try again.";
        }
        Refresh();
    }
}
