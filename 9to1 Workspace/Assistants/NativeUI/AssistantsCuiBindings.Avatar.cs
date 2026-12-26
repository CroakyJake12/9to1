namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private AssistantConfigurationDraft? _avatarDraft;
    private long _avatarDraftGeneration;
    private bool _avatarChooserVisible;
    private string? _dotPreview, _imageError;
    internal bool CanImportPhoto { get; set; }
    private IReadOnlyList<AvatarRow> _avatarRows = [];
    public sealed class AvatarRow
    {
        internal AvatarRow(AssistantAvatarCatalogue.Choice original) => Original = original;
        internal AssistantAvatarCatalogue.Choice Original { get; }
        public string Id => Original.Description + "-" + Original.Key;
        public string IconKey => Original.Key;
        public string Label => Original.Label;
        public string Description => Original.Description;
    }
    private bool CanChooseAvatar => Current && !_unavailable && !_snapshot.IsRetiring &&
        _route == "configuration" && _draft is not null && !Busy;
    private bool HasCurrentAvatarRows => CanChooseAvatar && _avatarChooserVisible &&
        ReferenceEquals(_draft, _avatarDraft) && _draft!.OriginalGeneration == _avatarDraftGeneration;
    internal void ShowAvatarChooser()
    {
        if (!CanChooseAvatar) return;
        _avatarDraft = _draft; _avatarDraftGeneration = _draft!.OriginalGeneration;
        _dotPreview = AssistantAvatarCatalogue.DisplayKey(_draft.Configuration.IconResourceId, _draft.Configuration.Name);
        if (!AssistantAvatarCatalogue.TryDot(_dotPreview, out _, out _)) _dotPreview = AssistantAvatarCatalogue.DisplayKey(null, _draft.Configuration.Name);
        BuildAvatarPalette();
        _avatarChooserVisible = true; Refresh();
    }
    internal void CancelAvatarChooser() { _avatarChooserVisible = false; _avatarRows = []; Refresh(); }
    internal void ChooseOriginalAvatar(object? parameter)
    {
        if (!IsCurrentAvatarRow(parameter) || parameter is not AvatarRow row) return;
        if (AssistantAvatarCatalogue.TryDot(row.Original.Key, out _, out _))
        {
            _dotPreview = row.Original.Key;
            BuildAvatarPalette();
            RefreshAvatarConfiguration();
            return;
        }
        SetDraftAvatar(row.Original.Key);
    }
    private void BuildAvatarPalette()
    {
        AssistantAvatarCatalogue.TryDot(_dotPreview, out var colour, out var face);
        var tones = AssistantAvatarCatalogue.Colours.Select((name, index) => new AvatarRow(
            new(AssistantAvatarCatalogue.Dot(index, face), name, "Colour")));
        var faces = AssistantAvatarCatalogue.Faces.Select((name, index) => new AvatarRow(
            new(AssistantAvatarCatalogue.Dot(colour, index), name, "Expression")));
        _avatarRows = Array.AsReadOnly(tones.Concat(faces)
            .Concat(AssistantAvatarCatalogue.Choices.Select(c => new AvatarRow(c))).ToArray());
    }
    internal void AcceptDot()
    {
        if (HasCurrentAvatarRows && AssistantAvatarCatalogue.TryDot(_dotPreview, out _, out _)) SetDraftAvatar(_dotPreview!);
    }
    internal void SetPhotoError(string? message) { _imageError = message; RefreshAvatarConfiguration(); }
    internal void SetDraftAvatar(string key)
    {
        if (!CanChooseAvatar || _draft is not { } draft) return;
        _imageError = null;
        draft.SetConfiguration(draft.Configuration with { IconResourceId = key });
        _avatarChooserVisible = false; _avatarRows = []; Refresh();
    }
    private bool IsCurrentAvatarRow(object? value) => HasCurrentAvatarRows && value is AvatarRow row &&
        _avatarRows.Any(original => ReferenceEquals(original, row));
    private bool TryGetAvatarItemValue(object item, string path, out object? value)
    {
        value = null;
        if (!IsCurrentAvatarRow(item) || item is not AvatarRow row) return false;
        value = path switch { "Id" => row.Id, "IconKey" => row.IconKey, "Label" => row.Label, "Description" => row.Description, _ => null };
        return path is "Id" or "IconKey" or "Label" or "Description";
    }
    private void RefreshAvatarConfiguration()
    {
        if (_avatarChooserVisible && (_route != "configuration" || !ReferenceEquals(_draft, _avatarDraft) ||
            _draft?.OriginalGeneration != _avatarDraftGeneration)) { _avatarChooserVisible = false; _avatarRows = []; }
        var key = _avatarChooserVisible && _dotPreview is not null ? _dotPreview :
            AssistantAvatarCatalogue.DisplayKey(_draft?.Configuration.IconResourceId, _draft?.Configuration.Name);
        Set("CanChooseAvatar", CanChooseAvatar);
        Set("CanUploadPhoto", CanImportPhoto);
        Set("DraftAvatarKey", key);
        Set("DraftAvatarLabel", AssistantAvatarCatalogue.Label(key));
        Set("ShowPhotoError", _imageError is not null);
        Set("AvatarResourceStatus", _imageError ?? "");
        Set("ShowAvatarChooser", _avatarChooserVisible); Set("CanSelectAvatar", HasCurrentAvatarRows);
        if (HasCurrentAvatarRows)
        {
            Set("AvatarColours", _avatarRows.Where(row => row.Description == "Colour").ToArray());
            Set("AvatarFaces", _avatarRows.Where(row => row.Description == "Expression").ToArray());
            Set("AvatarChoices", _avatarRows.Where(row => !AssistantAvatarCatalogue.TryDot(row.IconKey, out _, out _)).ToArray());
        }
        else
        {
            Set("AvatarColours", Array.Empty<AvatarRow>()); Set("AvatarFaces", Array.Empty<AvatarRow>());
            Set("AvatarChoices", Array.Empty<AvatarRow>());
        }
        var selected = _snapshot.SelectedAssistant?.Configuration.IconResourceId;
        var avatar = AssistantAvatarCatalogue.DisplayKey(selected, _snapshot.SelectedAssistant?.Configuration.Name);
        Set("SelectedAssistantAvatarKey", avatar);
        Set("SelectedAssistantAvatarLabel", "Assistant icon: " + AssistantAvatarCatalogue.Label(avatar));
    }
}
