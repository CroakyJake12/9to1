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

namespace Haven.Desktop.Views.Pages.Experiments;

/// <summary>Customer-facing Experiments &amp; Train Qualification drawer (R-0020 / V10-REQ-00522..00524).
/// Backed exclusively by canonical <see cref="V10ExperimentService"/>.</summary>
internal sealed class ExperimentsCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10ExperimentService? _service;
    private readonly CuiSceneHost _host;
    private string _trialId = string.Empty;
    private string _leftTrialId = string.Empty;
    private string _rightTrialId = string.Empty;
    private string _trainingRunId = string.Empty;
    private string _trialTitle = string.Empty;
    private string _trialSummary = string.Empty;
    private string _comparisonSummary = string.Empty;
    private string _trainingSummary = string.Empty;
    private string _status = "Inspect experiment trials, compare outcomes and check Train status.";
    private bool _busy;
    private bool _disposed;

    public ExperimentsCuiView(V10ExperimentService? service)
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
            using var stream = typeof(ExperimentsCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Experiments.Trials.cui")
                ?? throw new InvalidDataException("The authored Experiments CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Experiments.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("experiments.trials", "Experiments", "Experiments",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[Experiments] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[Experiments] {exception}");
            _status = "Experiments could not start: " + exception.Message;
            Notify();
        }
    }

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Experiments.TrialId": _trialId = text; Notify(); return true;
            case "Experiments.LeftTrialId": _leftTrialId = text; Notify(); return true;
            case "Experiments.RightTrialId": _rightTrialId = text; Notify(); return true;
            case "Experiments.TrainingRunId": _trainingRunId = text; Notify(); return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Experiments.Status" => _status,
            "Experiments.TrialId" => _trialId,
            "Experiments.LeftTrialId" => _leftTrialId,
            "Experiments.RightTrialId" => _rightTrialId,
            "Experiments.TrainingRunId" => _trainingRunId,
            "Experiments.HasTrial" => !string.IsNullOrEmpty(_trialTitle),
            "Experiments.TrialTitle" => _trialTitle,
            "Experiments.TrialSummary" => _trialSummary,
            "Experiments.HasComparison" => !string.IsNullOrEmpty(_comparisonSummary),
            "Experiments.ComparisonSummary" => _comparisonSummary,
            "Experiments.HasTraining" => !string.IsNullOrEmpty(_trainingSummary),
            "Experiments.TrainingSummary" => _trainingSummary,
            "Experiments.CanOpenTrial" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_trialId),
            "Experiments.CanCompare" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_leftTrialId) && !string.IsNullOrWhiteSpace(_rightTrialId),
            "Experiments.CanOpenTraining" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_trainingRunId),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "experiments.close" => true,
        "experiments.open-trial" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_trialId),
        "experiments.compare" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_leftTrialId) && !string.IsNullOrWhiteSpace(_rightTrialId),
        "experiments.open-training" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_trainingRunId),
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "experiments.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Experiments service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "experiments.open-trial")
            {
                var trial = await _service.OpenTrialForReviewAsync(_trialId.Trim(), token);
                _trialTitle = trial.Question;
                _trialSummary = $"{trial.Surface} · {trial.State} · {trial.Measurements.Count} measurement(s)";
                _status = trial.Message;
            }
            else if (command == "experiments.compare")
            {
                var cmp = await _service.CompareTrialsAsync(_leftTrialId.Trim(), _rightTrialId.Trim(), token);
                _comparisonSummary = $"{cmp.ConfigurationDifferences.Count} config / {cmp.ResultDifferences.Count} result difference(s) · {cmp.Message}";
                _status = cmp.Message;
            }
            else if (command == "experiments.open-training")
            {
                var run = await _service.GetTrainingAsync(_trainingRunId.Trim(), token);
                _trainingSummary = $"{run.BaseModel} ({run.Method}) · {run.State}";
                _status = $"Training run loaded ({run.State}).";
            }
        }
        catch (Exception ex) { _status = ex.Message; }
        finally { _busy = false; Notify(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
