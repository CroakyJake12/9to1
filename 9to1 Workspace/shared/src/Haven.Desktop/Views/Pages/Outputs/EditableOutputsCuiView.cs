using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Outputs;

internal sealed record OutputArtifactRow(string Key, string Label, string Kind);
internal sealed record OutputClaimRow(string LinkId, string Claim, string StatusLine);
internal sealed record OutputChangeRow(string ItemId, string Description, string StateLabel);

/// <summary>Customer-facing Editable Outputs &amp; Change Review drawer (R-0019 / V10-REQ-00521).
/// Backed exclusively by canonical <see cref="IEditableOutputService"/>.</summary>
internal sealed class EditableOutputsCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10EditableOutputService? _service;
    private readonly CuiSceneHost _host;
    private EditableOutputCardView? _card;
    private EditableOutputChangeSetView? _changeSet;
    private string _outputId = string.Empty;
    private string _changeSetId = string.Empty;
    private string _status = "Review editable results, evidence links and related changes.";
    private bool _busy;
    private bool _disposed;

    public EditableOutputsCuiView(V10EditableOutputService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(EditableOutputsCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Outputs.EditableOutputs.cui")
                ?? throw new InvalidDataException("The authored Editable outputs CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "EditableOutputs.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("outputs.editable", "Editable outputs", "Outputs",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { _status = "Editable outputs could not start: " + exception.Message; Notify(); }
    }

    private OutputArtifactRow[] Artifacts => _card?.CardArtifacts
        .Select((a, idx) => new OutputArtifactRow($"{a.Kind}-{idx}", a.Label, a.IsSavedNativeItem ? "Native" : a.IsPreview ? "Preview" : a.IsExportedFile ? "Export" : a.IsSharedVersion ? "Shared" : a.Kind))
        .ToArray() ?? [];

    private OutputClaimRow[] Claims => _card?.Claims
        .Select(c => new OutputClaimRow(c.LinkId, c.Claim, string.IsNullOrWhiteSpace(c.Limitation) ? c.Status : $"{c.Status} · {c.Limitation}"))
        .ToArray() ?? [];

    private OutputChangeRow[] ChangeItems => _changeSet?.Items
        .Select(i => new OutputChangeRow(i.ItemId, i.Description, char.ToUpperInvariant(i.State[0]) + i.State[1..]))
        .ToArray() ?? [];

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Outputs.OutputId": _outputId = text; Notify(); return true;
            case "Outputs.ChangeSetId": _changeSetId = text; Notify(); return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Outputs.Status" => _status,
            "Outputs.OutputId" => _outputId,
            "Outputs.ChangeSetId" => _changeSetId,
            "Outputs.ShowEmpty" => _card is null && _changeSet is null,
            "Outputs.HasCard" => _card is not null,
            "Outputs.CardTitle" => _card?.Title ?? string.Empty,
            "Outputs.CardMeta" => _card is null ? string.Empty : $"{_card.NativeApp} · {_card.NativeFormat}",
            "Outputs.Artifacts" => Artifacts,
            "Outputs.HasClaims" => (_card?.Claims.Count ?? 0) > 0,
            "Outputs.Claims" => Claims,
            "Outputs.ChangeItems" => ChangeItems,
            "Outputs.CanOpenCard" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_outputId),
            "Outputs.CanOpenChanges" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_changeSetId),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is OutputArtifactRow a)
        {
            value = path switch { "artifact.Key" => a.Key, "artifact.Label" => a.Label, "artifact.Kind" => a.Kind, _ => null };
            return value is not null;
        }
        if (item is OutputClaimRow c)
        {
            value = path switch { "claim.LinkId" => c.LinkId, "claim.Claim" => c.Claim, "claim.StatusLine" => c.StatusLine, _ => null };
            return value is not null;
        }
        if (item is OutputChangeRow ch)
        {
            value = path switch { "change.ItemId" => ch.ItemId, "change.Description" => ch.Description, "change.StateLabel" => ch.StateLabel, _ => null };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "outputs.close" => true,
        "outputs.open-card" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_outputId),
        "outputs.open-changes" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_changeSetId),
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "outputs.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Editable outputs service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "outputs.open-card")
            {
                _card = await _service.OpenOutputCardAsync(_outputId.Trim(), token);
                _status = _card.Message;
            }
            else if (command == "outputs.open-changes")
            {
                _changeSet = await _service.OpenChangeSetAsync(_changeSetId.Trim(), token);
                _status = _changeSet.Message;
            }
        }
        catch (Exception exception) { _status = exception.Message; }
        finally { _busy = false; Notify(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
