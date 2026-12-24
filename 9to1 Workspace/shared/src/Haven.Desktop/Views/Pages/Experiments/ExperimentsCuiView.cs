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

namespace Haven.Desktop.Views.Pages.Experiments;

/// <summary>Customer-facing Experiments &amp; Train Qualification drawer (R-0020 / V10-REQ-00522..00524).
/// Backed exclusively by canonical <see cref="V10ExperimentService"/>.</summary>
internal sealed class ExperimentsCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10ExperimentService? _service;
    private readonly CuiSceneHost _host;
    private IReadOnlyList<ExperimentTrialView> _trials = [];
    private IReadOnlyList<TrainingRun> _runs = [];
    private int _trialIndex = -1;
    private int _leftTrialIndex = -1;
    private int _rightTrialIndex = -1;
    private int _trainingRunIndex = -1;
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

    public void OnDrawerOpened()
    {
        Notify();
        _ = RefreshAsync();
    }

    public void OnActiveContextChanged() => _ = RefreshAsync();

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

    private async Task RefreshAsync(CancellationToken token = default)
    {
        if (_service is null || _disposed) return;
        try
        {
            var trials = await _service.ListRecentTrialsAsync(token);
            var runs = await _service.ListRecentTrainingRunsAsync(token);
            if (_disposed) return;
            var previousTrial = _trialIndex >= 0 && _trialIndex < _trials.Count ? _trials[_trialIndex].TrialId : null;
            var previousLeft = _leftTrialIndex >= 0 && _leftTrialIndex < _trials.Count ? _trials[_leftTrialIndex].TrialId : null;
            var previousRight = _rightTrialIndex >= 0 && _rightTrialIndex < _trials.Count ? _trials[_rightTrialIndex].TrialId : null;
            var previousRun = _trainingRunIndex >= 0 && _trainingRunIndex < _runs.Count ? _runs[_trainingRunIndex].TrainingRunId : null;
            _trials = trials;
            _runs = runs;
            _trialIndex = IndexOfTrial(previousTrial, 0);
            _leftTrialIndex = IndexOfTrial(previousLeft, 0);
            _rightTrialIndex = IndexOfTrial(previousRight, trials.Count > 1 ? 1 : 0);
            _trainingRunIndex = IndexOfRun(previousRun, 0);
            _trialTitle = string.Empty;
            _trialSummary = string.Empty;
            _comparisonSummary = string.Empty;
            _trainingSummary = string.Empty;
            _status = trials.Count == 0 && runs.Count == 0
                ? "No experiment trials or training runs are recorded yet."
                : $"Loaded {trials.Count} trial(s) and {runs.Count} training run(s).";
            Notify();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status = ex.Message; Notify(); }
    }

    private int IndexOfTrial(string? trialId, int fallback) =>
        string.IsNullOrEmpty(trialId) ? (_trials.Count > 0 ? Math.Min(fallback, _trials.Count - 1) : -1) : IndexOfTrialId(trialId);
    private int IndexOfTrialId(string trialId)
    {
        for (var i = 0; i < _trials.Count; i++)
            if (string.Equals(_trials[i].TrialId, trialId, StringComparison.Ordinal)) return i;
        return _trials.Count > 0 ? 0 : -1;
    }
    private int IndexOfRun(string? runId, int fallback) =>
        string.IsNullOrEmpty(runId) ? (_runs.Count > 0 ? Math.Min(fallback, _runs.Count - 1) : -1) : IndexOfRunId(runId);
    private int IndexOfRunId(string runId)
    {
        for (var i = 0; i < _runs.Count; i++)
            if (string.Equals(_runs[i].TrainingRunId, runId, StringComparison.Ordinal)) return i;
        return _runs.Count > 0 ? 0 : -1;
    }

    private string[] TrialOptions()
    {
        var rows = new string[_trials.Count];
        for (var i = 0; i < _trials.Count; i++)
        {
            var trial = _trials[i];
            var question = trial.Question.Length <= 42 ? trial.Question : trial.Question[..42] + "…";
            rows[i] = $"{trial.TrialId} — {question} ({trial.State})";
        }
        return rows;
    }

    private string[] TrainingOptions()
    {
        var rows = new string[_runs.Count];
        for (var i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            rows[i] = $"{run.TrainingRunId} — {run.BaseModel} ({run.State})";
        }
        return rows;
    }

    private bool ValidTrialIndex(int index) => index >= 0 && index < _trials.Count;
    private bool ValidRunIndex(int index) => index >= 0 && index < _runs.Count;

    public bool TrySetValue(string path, object? value)
    {
        var index = ReadIndex(value);
        switch (path)
        {
            case "Experiments.TrialIndex":
                if (index is null) return false;
                _trialIndex = ValidTrialIndex(index.Value) ? index.Value : -1;
                _trialTitle = string.Empty; _trialSummary = string.Empty;
                Notify(); return true;
            case "Experiments.LeftTrialIndex":
                if (index is null) return false;
                _leftTrialIndex = ValidTrialIndex(index.Value) ? index.Value : -1;
                Notify(); return true;
            case "Experiments.RightTrialIndex":
                if (index is null) return false;
                _rightTrialIndex = ValidTrialIndex(index.Value) ? index.Value : -1;
                Notify(); return true;
            case "Experiments.TrainingRunIndex":
                if (index is null) return false;
                _trainingRunIndex = ValidRunIndex(index.Value) ? index.Value : -1;
                _trainingSummary = string.Empty;
                Notify(); return true;
            default: return false;
        }
    }

    private static int? ReadIndex(object? value)
    {
        if (value is int typed) return typed;
        if (value is string text && int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return null;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Experiments.Status" => _status,
            "Experiments.TrialOptions" => TrialOptions(),
            "Experiments.LeftTrialOptions" => TrialOptions(),
            "Experiments.RightTrialOptions" => TrialOptions(),
            "Experiments.TrainingRunOptions" => TrainingOptions(),
            "Experiments.TrialIndex" => ValidTrialIndex(_trialIndex) ? _trialIndex : -1,
            "Experiments.LeftTrialIndex" => ValidTrialIndex(_leftTrialIndex) ? _leftTrialIndex : -1,
            "Experiments.RightTrialIndex" => ValidTrialIndex(_rightTrialIndex) ? _rightTrialIndex : -1,
            "Experiments.TrainingRunIndex" => ValidRunIndex(_trainingRunIndex) ? _trainingRunIndex : -1,
            "Experiments.NoTrials" => _trials.Count == 0,
            "Experiments.NoTrainingRuns" => _runs.Count == 0,
            "Experiments.HasTrial" => !string.IsNullOrEmpty(_trialTitle),
            "Experiments.TrialTitle" => _trialTitle,
            "Experiments.TrialSummary" => _trialSummary,
            "Experiments.HasComparison" => !string.IsNullOrEmpty(_comparisonSummary),
            "Experiments.ComparisonSummary" => _comparisonSummary,
            "Experiments.HasTraining" => !string.IsNullOrEmpty(_trainingSummary),
            "Experiments.TrainingSummary" => _trainingSummary,
            "Experiments.CanRefresh" => !_busy && _service is not null,
            "Experiments.CanOpenTrial" => !_busy && _service is not null && ValidTrialIndex(_trialIndex),
            "Experiments.CanCompare" => !_busy && _service is not null && ValidTrialIndex(_leftTrialIndex) && ValidTrialIndex(_rightTrialIndex),
            "Experiments.CanOpenTraining" => !_busy && _service is not null && ValidRunIndex(_trainingRunIndex),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "experiments.close" => true,
        "experiments.refresh" => !_busy && _service is not null,
        "experiments.open-trial" => !_busy && _service is not null && ValidTrialIndex(_trialIndex),
        "experiments.compare" => !_busy && _service is not null && ValidTrialIndex(_leftTrialIndex) && ValidTrialIndex(_rightTrialIndex),
        "experiments.open-training" => !_busy && _service is not null && ValidRunIndex(_trainingRunIndex),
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
            if (command == "experiments.refresh")
            {
                _busy = false;
                await RefreshAsync(token);
                return;
            }
            if (command == "experiments.open-trial" && ValidTrialIndex(_trialIndex))
            {
                var trial = await _service.OpenTrialForReviewAsync(_trials[_trialIndex].TrialId, token);
                _trialTitle = trial.Question;
                _trialSummary = $"{trial.Surface} · {trial.State} · {trial.Measurements.Count} measurement(s)";
                _status = trial.Message;
            }
            else if (command == "experiments.compare" && ValidTrialIndex(_leftTrialIndex) && ValidTrialIndex(_rightTrialIndex))
            {
                var cmp = await _service.CompareTrialsAsync(_trials[_leftTrialIndex].TrialId,
                    _trials[_rightTrialIndex].TrialId, token);
                _comparisonSummary = $"{cmp.ConfigurationDifferences.Count} config / {cmp.ResultDifferences.Count} result difference(s) · {cmp.Message}";
                _status = cmp.Message;
            }
            else if (command == "experiments.open-training" && ValidRunIndex(_trainingRunIndex))
            {
                var run = await _service.GetTrainingAsync(_runs[_trainingRunIndex].TrainingRunId, token);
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
