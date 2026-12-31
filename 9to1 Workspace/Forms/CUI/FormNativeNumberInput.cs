using System.Text.Json;
using Avalonia.Controls;

namespace HavenOS.Forms;

/// <summary>Preserves the visible numeric draft. NumericUpDown retains its last View.Value when View.Text
/// cannot parse; forwarding that text lets the canonical validator block stale-value submission.</summary>
internal sealed class FormNativeNumberInput : IDisposable
{
    public NumericUpDown View { get; } = FormControls.Number();
    private readonly Action<JsonElement> _changed;
    private string? _last;
    private bool _disposed;
    private string? _initialDraft;

    public FormNativeNumberInput(decimal? value, Action<JsonElement> changed, string? draftText = null)
    {
        View.Minimum = decimal.MinValue; View.Maximum = decimal.MaxValue; View.Value = value;
        _initialDraft = draftText;
        if (draftText is not null) View.Text = draftText;
        _changed = changed;
        View.ValueChanged += ChangedValue; View.PropertyChanged += ChangedText;
        // NumericUpDown's initialization formats View.Value, replacing unparseable View.Text.
        // Restore the retained draft after that formatting and before template binding.
        View.Initialized += RestoreInitialDraft;
    }
    private void RestoreInitialDraft(object? sender, EventArgs args)
    {
        if (_initialDraft is { } draft && !_disposed) View.Text = draft;
        _initialDraft = null;
        View.Initialized -= RestoreInitialDraft;
    }
    private void ChangedValue(object? sender, NumericUpDownValueChangedEventArgs args) => Publish(JsonSerializer.SerializeToElement(View.Value));
    private void ChangedText(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != NumericUpDown.TextProperty) return;
        Publish(string.IsNullOrWhiteSpace(View.Text) ? JsonSerializer.SerializeToElement<decimal?>(null)
            : decimal.TryParse(View.Text, View.ParsingNumberStyle, View.NumberFormat, out var value)
                ? JsonSerializer.SerializeToElement(value) : JsonSerializer.SerializeToElement(View.Text));
    }
    private void Publish(JsonElement value)
    {
        if (_disposed || !View.IsEffectivelyEnabled) return;
        var current = value.GetRawText();
        if (_last == current) return;
        _last = current; _changed(value);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; View.Initialized -= RestoreInitialDraft;
        View.ValueChanged -= ChangedValue; View.PropertyChanged -= ChangedText; View.IsEnabled = false;
    }
}
