using System.ComponentModel;
using System.Globalization;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Experiments;

/// <summary>Renders authored Experiments.cui through the real CUI scene host.
/// Trial records, comparisons, candidate selection/application and the Train
/// evaluation/qualification/promotion/rollback workflow are owned by canonical
/// IExperimentService and ITrainingService.</summary>
internal sealed class ExperimentsCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10ExperimentService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _trialId = "trial-1", _surface = "ai-studio", _question = "Which synthetic prompt setting is faster?";
    private string _selectedInputs = "synthetic-input-1,synthetic-input-2", _effectiveModel = "synthetic/model-a", _baseline = "synthetic-baseline-1";
    private string _settings = "temperature=0.2; max_tokens=256", _measurements = "latency=120ms|measured|synthetic://evidence/run-1; quality=0.82|estimated|synthetic://evidence/quality-1";
    private string _outcomeTrialId = "trial-1", _outcomeState = "completed", _outcomeMeasurements = "latency=95ms|measured|synthetic://evidence/run-1; quality=0.86|estimated|synthetic://evidence/quality-2", _outcomeEvidence = "", _outcomeLimitations = "", _outcomeFailureReason = "";
    private string _leftTrialId = "trial-1", _rightTrialId = "trial-2";
    private string _baseModel = "synthetic/base-model", _baseHash = "sha256:synthetic-base", _method = "lora", _runtime = "synthetic-runtime";
    private string _licenceEvidence = "synthetic://licences/base-1", _datasetProvenance = "synthetic://datasets/dataset-1", _trainableModules = "down,up", _frozenModules = "router,shared-experts";
    private string _licenceEligible = "true", _hyperparameters = "lr=0.0001";
    private string _artifactHash = "sha256:synthetic-checkpoint", _optimizerState = "synthetic-optimizer", _baselineArtifact = "synthetic://artifacts/baseline-1", _evaluationEvidenceRef = "synthetic://evidence/eval-1";
    private string _baselineScore = "0.60", _candidateScore = "0.80", _heldOutTasks = "synthetic-heldout-1,synthetic-heldout-2", _lossOnly = "false", _trainingRunId = "";
    private string _selectionId = "selection-1", _selectionTrialId = "trial-1", _candidateKind = "experiment-result", _candidateVersion = "v1", _destinationKind = "artifact", _destination = "synthetic://artifacts/result-v1";
    private string _applySucceeded = "true", _acknowledgement = "Synthetic artifact destination accepted v1", _applyFailureReason = "";
    private string _status = "Synthetic-only experiment trials, comparison and selection. No real inference or GPU job is started and no real serving model is changed.";
    private string _trialMessage = "No trial opened yet.", _outcomeMessage = "No outcome recorded yet.", _comparisonMessage = "No comparison yet.", _trainingMessage = "No Train run yet.", _selectionMessage = "No candidate selected yet.";

    public ExperimentsCuiView(V10ExperimentService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(ExperimentsCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Experiments.Trials.cui")
                ?? throw new InvalidDataException("The authored experiments CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Experiments.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("experiments.trials", "Experiment trials and selection", "Experiments", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Experiments unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Experiments (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string TrialId { get => _trialId; set { _trialId = value; Notify(); } }
    public string Surface { get => _surface; set { _surface = value; Notify(); } }
    public string Question { get => _question; set { _question = value; Notify(); } }
    public string SelectedInputs { get => _selectedInputs; set { _selectedInputs = value; Notify(); } }
    public string EffectiveModel { get => _effectiveModel; set { _effectiveModel = value; Notify(); } }
    public string Baseline { get => _baseline; set { _baseline = value; Notify(); } }
    public string Settings { get => _settings; set { _settings = value; Notify(); } }
    public string Measurements { get => _measurements; set { _measurements = value; Notify(); } }
    public string OutcomeTrialId { get => _outcomeTrialId; set { _outcomeTrialId = value; Notify(); } }
    public string OutcomeState { get => _outcomeState; set { _outcomeState = value; Notify(); } }
    public string OutcomeMeasurements { get => _outcomeMeasurements; set { _outcomeMeasurements = value; Notify(); } }
    public string OutcomeEvidence { get => _outcomeEvidence; set { _outcomeEvidence = value; Notify(); } }
    public string OutcomeLimitations { get => _outcomeLimitations; set { _outcomeLimitations = value; Notify(); } }
    public string OutcomeFailureReason { get => _outcomeFailureReason; set { _outcomeFailureReason = value; Notify(); } }
    public string LeftTrialId { get => _leftTrialId; set { _leftTrialId = value; Notify(); } }
    public string RightTrialId { get => _rightTrialId; set { _rightTrialId = value; Notify(); } }
    public string BaseModel { get => _baseModel; set { _baseModel = value; Notify(); } }
    public string BaseHash { get => _baseHash; set { _baseHash = value; Notify(); } }
    public string Method { get => _method; set { _method = value; Notify(); } }
    public string Runtime { get => _runtime; set { _runtime = value; Notify(); } }
    public string LicenceEvidence { get => _licenceEvidence; set { _licenceEvidence = value; Notify(); } }
    public string DatasetProvenance { get => _datasetProvenance; set { _datasetProvenance = value; Notify(); } }
    public string TrainableModules { get => _trainableModules; set { _trainableModules = value; Notify(); } }
    public string FrozenModules { get => _frozenModules; set { _frozenModules = value; Notify(); } }
    public string LicenceEligible { get => _licenceEligible; set { _licenceEligible = value; Notify(); } }
    public string Hyperparameters { get => _hyperparameters; set { _hyperparameters = value; Notify(); } }
    public string ArtifactHash { get => _artifactHash; set { _artifactHash = value; Notify(); } }
    public string OptimizerState { get => _optimizerState; set { _optimizerState = value; Notify(); } }
    public string BaselineArtifact { get => _baselineArtifact; set { _baselineArtifact = value; Notify(); } }
    public string EvaluationEvidenceRef { get => _evaluationEvidenceRef; set { _evaluationEvidenceRef = value; Notify(); } }
    public string BaselineScore { get => _baselineScore; set { _baselineScore = value; Notify(); } }
    public string CandidateScore { get => _candidateScore; set { _candidateScore = value; Notify(); } }
    public string HeldOutTasks { get => _heldOutTasks; set { _heldOutTasks = value; Notify(); } }
    public string LossOnly { get => _lossOnly; set { _lossOnly = value; Notify(); } }
    public string TrainingRunId { get => _trainingRunId; set { _trainingRunId = value; Notify(); } }
    public string SelectionId { get => _selectionId; set { _selectionId = value; Notify(); } }
    public string SelectionTrialId { get => _selectionTrialId; set { _selectionTrialId = value; Notify(); } }
    public string CandidateKind { get => _candidateKind; set { _candidateKind = value; Notify(); } }
    public string CandidateVersion { get => _candidateVersion; set { _candidateVersion = value; Notify(); } }
    public string DestinationKind { get => _destinationKind; set { _destinationKind = value; Notify(); } }
    public string Destination { get => _destination; set { _destination = value; Notify(); } }
    public string ApplySucceeded { get => _applySucceeded; set { _applySucceeded = value; Notify(); } }
    public string Acknowledgement { get => _acknowledgement; set { _acknowledgement = value; Notify(); } }
    public string ApplyFailureReason { get => _applyFailureReason; set { _applyFailureReason = value; Notify(); } }
    public string TrialMessage { get => _trialMessage; private set { _trialMessage = value; Notify(); } }
    public string OutcomeMessage { get => _outcomeMessage; private set { _outcomeMessage = value; Notify(); } }
    public string ComparisonMessage { get => _comparisonMessage; private set { _comparisonMessage = value; Notify(); } }
    public string TrainingMessage { get => _trainingMessage; private set { _trainingMessage = value; Notify(); } }
    public string SelectionMessage { get => _selectionMessage; private set { _selectionMessage = value; Notify(); } }
    public string TrainingRunDisplay => TrainingRunId.Trim().Length == 0 ? "Training run: none yet (admit a Train run first)" : "Training run for selection: " + TrainingRunId.Trim();
    public bool CanOpenTrial => _service is not null && NotBlank(TrialId, Surface, Question, SelectedInputs, EffectiveModel, Baseline, Settings, Measurements);
    public bool CanRecordOutcome => _service is not null && NotBlank(OutcomeTrialId, OutcomeState);
    public bool CanCompare => _service is not null && NotBlank(LeftTrialId, RightTrialId);
    public bool CanAdmitTraining => _service is not null && NotBlank(BaseModel, BaseHash, Method, Runtime, LicenceEvidence, DatasetProvenance, TrainableModules, Hyperparameters);
    public bool CanUseTrainingRun => _service is not null && TrainingRunId.Trim().Length > 0;
    public bool CanSelectResult => _service is not null && NotBlank(SelectionId, SelectionTrialId, CandidateKind, CandidateVersion, DestinationKind, Destination);
    public bool CanOpenSelection => _service is not null && SelectionId.Trim().Length > 0;
    public bool CanApplySelection => _service is not null && SelectionId.Trim().Length > 0 && ApplySucceeded.Trim().Length > 0;

    private static bool NotBlank(params string[] values) => values.All(value => value.Trim().Length > 0);

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Experiments.TrialId": TrialId = text; return true;
            case "Experiments.Surface": Surface = text; return true;
            case "Experiments.Question": Question = text; return true;
            case "Experiments.SelectedInputs": SelectedInputs = text; return true;
            case "Experiments.EffectiveModel": EffectiveModel = text; return true;
            case "Experiments.Baseline": Baseline = text; return true;
            case "Experiments.Settings": Settings = text; return true;
            case "Experiments.Measurements": Measurements = text; return true;
            case "Experiments.OutcomeTrialId": OutcomeTrialId = text; return true;
            case "Experiments.OutcomeState": OutcomeState = text; return true;
            case "Experiments.OutcomeMeasurements": OutcomeMeasurements = text; return true;
            case "Experiments.OutcomeEvidence": OutcomeEvidence = text; return true;
            case "Experiments.OutcomeLimitations": OutcomeLimitations = text; return true;
            case "Experiments.OutcomeFailureReason": OutcomeFailureReason = text; return true;
            case "Experiments.LeftTrialId": LeftTrialId = text; return true;
            case "Experiments.RightTrialId": RightTrialId = text; return true;
            case "Experiments.BaseModel": BaseModel = text; return true;
            case "Experiments.BaseHash": BaseHash = text; return true;
            case "Experiments.Method": Method = text; return true;
            case "Experiments.Runtime": Runtime = text; return true;
            case "Experiments.LicenceEvidence": LicenceEvidence = text; return true;
            case "Experiments.DatasetProvenance": DatasetProvenance = text; return true;
            case "Experiments.TrainableModules": TrainableModules = text; return true;
            case "Experiments.FrozenModules": FrozenModules = text; return true;
            case "Experiments.LicenceEligible": LicenceEligible = text; return true;
            case "Experiments.Hyperparameters": Hyperparameters = text; return true;
            case "Experiments.ArtifactHash": ArtifactHash = text; return true;
            case "Experiments.OptimizerState": OptimizerState = text; return true;
            case "Experiments.BaselineArtifact": BaselineArtifact = text; return true;
            case "Experiments.EvaluationEvidenceRef": EvaluationEvidenceRef = text; return true;
            case "Experiments.BaselineScore": BaselineScore = text; return true;
            case "Experiments.CandidateScore": CandidateScore = text; return true;
            case "Experiments.HeldOutTasks": HeldOutTasks = text; return true;
            case "Experiments.LossOnly": LossOnly = text; return true;
            case "Experiments.TrainingRunId": TrainingRunId = text; return true;
            case "Experiments.SelectionId": SelectionId = text; return true;
            case "Experiments.SelectionTrialId": SelectionTrialId = text; return true;
            case "Experiments.CandidateKind": CandidateKind = text; return true;
            case "Experiments.CandidateVersion": CandidateVersion = text; return true;
            case "Experiments.DestinationKind": DestinationKind = text; return true;
            case "Experiments.Destination": Destination = text; return true;
            case "Experiments.ApplySucceeded": ApplySucceeded = text; return true;
            case "Experiments.Acknowledgement": Acknowledgement = text; return true;
            case "Experiments.ApplyFailureReason": ApplyFailureReason = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Experiments.PanelOpen" => PanelOpen,
            "Experiments.Title" => Title,
            "Experiments.Status" => Status,
            "Experiments.TrialId" => TrialId,
            "Experiments.Surface" => Surface,
            "Experiments.Question" => Question,
            "Experiments.SelectedInputs" => SelectedInputs,
            "Experiments.EffectiveModel" => EffectiveModel,
            "Experiments.Baseline" => Baseline,
            "Experiments.Settings" => Settings,
            "Experiments.Measurements" => Measurements,
            "Experiments.OutcomeTrialId" => OutcomeTrialId,
            "Experiments.OutcomeState" => OutcomeState,
            "Experiments.OutcomeMeasurements" => OutcomeMeasurements,
            "Experiments.OutcomeEvidence" => OutcomeEvidence,
            "Experiments.OutcomeLimitations" => OutcomeLimitations,
            "Experiments.OutcomeFailureReason" => OutcomeFailureReason,
            "Experiments.LeftTrialId" => LeftTrialId,
            "Experiments.RightTrialId" => RightTrialId,
            "Experiments.BaseModel" => BaseModel,
            "Experiments.BaseHash" => BaseHash,
            "Experiments.Method" => Method,
            "Experiments.Runtime" => Runtime,
            "Experiments.LicenceEvidence" => LicenceEvidence,
            "Experiments.DatasetProvenance" => DatasetProvenance,
            "Experiments.TrainableModules" => TrainableModules,
            "Experiments.FrozenModules" => FrozenModules,
            "Experiments.LicenceEligible" => LicenceEligible,
            "Experiments.Hyperparameters" => Hyperparameters,
            "Experiments.ArtifactHash" => ArtifactHash,
            "Experiments.OptimizerState" => OptimizerState,
            "Experiments.BaselineArtifact" => BaselineArtifact,
            "Experiments.EvaluationEvidenceRef" => EvaluationEvidenceRef,
            "Experiments.BaselineScore" => BaselineScore,
            "Experiments.CandidateScore" => CandidateScore,
            "Experiments.HeldOutTasks" => HeldOutTasks,
            "Experiments.LossOnly" => LossOnly,
            "Experiments.TrainingRunId" => TrainingRunId,
            "Experiments.SelectionId" => SelectionId,
            "Experiments.SelectionTrialId" => SelectionTrialId,
            "Experiments.CandidateKind" => CandidateKind,
            "Experiments.CandidateVersion" => CandidateVersion,
            "Experiments.DestinationKind" => DestinationKind,
            "Experiments.Destination" => Destination,
            "Experiments.ApplySucceeded" => ApplySucceeded,
            "Experiments.Acknowledgement" => Acknowledgement,
            "Experiments.ApplyFailureReason" => ApplyFailureReason,
            "Experiments.TrialMessage" => TrialMessage,
            "Experiments.OutcomeMessage" => OutcomeMessage,
            "Experiments.ComparisonMessage" => ComparisonMessage,
            "Experiments.TrainingMessage" => TrainingMessage,
            "Experiments.SelectionMessage" => SelectionMessage,
            "Experiments.TrainingRunDisplay" => TrainingRunDisplay,
            "Experiments.CanOpenTrial" => CanOpenTrial,
            "Experiments.CanRecordOutcome" => CanRecordOutcome,
            "Experiments.CanCompare" => CanCompare,
            "Experiments.CanAdmitTraining" => CanAdmitTraining,
            "Experiments.CanUseTrainingRun" => CanUseTrainingRun,
            "Experiments.CanSelectResult" => CanSelectResult,
            "Experiments.CanOpenSelection" => CanOpenSelection,
            "Experiments.CanApplySelection" => CanApplySelection,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "experiments.toggle" or "experiments.close" => true,
        "experiments.open-trial" => CanOpenTrial,
        "experiments.record-outcome" => CanRecordOutcome,
        "experiments.compare" => CanCompare,
        "experiments.admit-training" => CanAdmitTraining,
        "experiments.run-training" or "experiments.checkpoint-training" or "experiments.evaluate-training" or "experiments.qualify-training" or "experiments.promote-training" or "experiments.rollback-training" or "experiments.get-training" => CanUseTrainingRun,
        "experiments.select-result" => CanSelectResult,
        "experiments.open-selection" => CanOpenSelection,
        "experiments.apply-selection" => CanApplySelection,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical experiment service is not bound."; return; }
        try
        {
            if (command == "experiments.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "experiments.close") { PanelOpen = false; return; }
            if (command == "experiments.open-trial")
            {
                var trial = await _service.OpenTrialAsync(new ExperimentTrialRequest(
                    TrialId.Trim(), Surface.Trim(), Question.Trim(), ParseList(SelectedInputs), EffectiveModel.Trim(),
                    ParseSettings(Settings), Baseline.Trim(), ParseMeasurements(Measurements, "trial")), token);
                TrialMessage = FormatTrial(trial);
                OutcomeTrialId = trial.TrialId;
                Status = "Opened a synthetic experiment trial record with question, selected inputs, effective model/settings, baseline and labelled measurements.";
            }
            else if (command == "experiments.record-outcome")
            {
                var measurements = string.IsNullOrWhiteSpace(OutcomeMeasurements) ? null : ParseMeasurements(OutcomeMeasurements, "outcome");
                var outcome = await _service.RecordOutcomeAsync(OutcomeTrialId.Trim(), new ExperimentTrialOutcomeRequest(
                    OutcomeState.Trim(), measurements, ParseOptionalList(OutcomeEvidence), ParseOptionalList(OutcomeLimitations),
                    string.IsNullOrWhiteSpace(OutcomeFailureReason) ? null : OutcomeFailureReason.Trim()), token);
                OutcomeMessage = FormatTrial(outcome);
                TrialMessage = FormatTrial(outcome);
                Status = outcome.State == "failed"
                    ? "Recorded a failed synthetic trial; available evidence and failure limitation are retained."
                    : "Recorded a completed synthetic trial with labelled measurements, evidence and limitations.";
            }
            else if (command == "experiments.compare")
            {
                var comparison = await _service.CompareTrialsAsync(LeftTrialId.Trim(), RightTrialId.Trim(), token);
                ComparisonMessage = FormatComparison(comparison);
                Status = "Compared the two synthetic trials; configuration/result differences and estimated measurements are labelled.";
            }
            else if (command == "experiments.admit-training")
            {
                var run = await _service.AdmitTrainingAsync(new TrainingAdmissionRequest(
                    BaseModel.Trim(), BaseHash.Trim(), Method.Trim(), LicenceEvidence.Trim(),
                    ParseBool(LicenceEligible, "Licence eligible"), DatasetProvenance.Trim(), ParseList(TrainableModules),
                    ParseList(FrozenModules), Hyperparameters.Trim(), Runtime.Trim()), token);
                TrainingRunId = run.TrainingRunId;
                TrainingMessage = FormatRun(run, "Admitted Train run");
                Status = "Admitted a synthetic canonical Train run; no model weights were trained and no serving model was changed.";
            }
            else if (command == "experiments.run-training")
            {
                var run = await _service.RunTrainingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = FormatRun(run, "Started Train run");
                Status = "Started the synthetic Train run bookkeeping; no GPU or inference job was started.";
            }
            else if (command == "experiments.checkpoint-training")
            {
                var run = await _service.CheckpointTrainingAsync(TrainingRunId.Trim(), ArtifactHash.Trim(), OptimizerState.Trim(), token);
                TrainingMessage = FormatRun(run, "Checkpointed Train run");
                Status = "Recorded a synthetic checkpoint for the Train run.";
            }
            else if (command == "experiments.evaluate-training")
            {
                var evaluation = await _service.EvaluateTrainingAsync(new EvaluationRequest(
                    TrainingRunId.Trim(), ParseList(HeldOutTasks), BaselineArtifact.Trim(),
                    ParseDouble(BaselineScore, "Baseline score"), ParseDouble(CandidateScore, "Candidate score"),
                    EvaluationEvidenceRef.Trim(), ParseBool(LossOnly, "Loss only")), token);
                var run = await _service.GetTrainingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = $"{FormatEvaluation(evaluation)}\n{FormatRun(run, "Train run after evaluation")}";
                Status = evaluation.Passed
                    ? "Independent held-out evaluation passed for the synthetic Train run."
                    : "Evaluation did not pass; serving qualification and promotion remain blocked.";
            }
            else if (command == "experiments.qualify-training")
            {
                var run = await _service.QualifyServingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = FormatRun(run, "Qualified serving");
                Status = "Recorded separate Train serving qualification for the synthetic run.";
            }
            else if (command == "experiments.promote-training")
            {
                var run = await _service.PromoteTrainingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = FormatRun(run, "Promoted Train run");
                Status = "Promoted the synthetic Train run through Train's workflow; no real serving model was changed.";
            }
            else if (command == "experiments.rollback-training")
            {
                var run = await _service.RollbackTrainingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = FormatRun(run, "Rolled back Train run");
                Status = "Rolled back the synthetic Train run through Train's rollback workflow.";
            }
            else if (command == "experiments.get-training")
            {
                var run = await _service.GetTrainingAsync(TrainingRunId.Trim(), token);
                TrainingMessage = FormatRun(run, "Inspected Train run");
                Status = "Reloaded the persisted synthetic Train run and its evaluation/qualification/promotion state.";
            }
            else if (command == "experiments.select-result")
            {
                var selection = await _service.SelectResultAsync(new ExperimentSelectResultRequest(
                    SelectionId.Trim(), SelectionTrialId.Trim(), CandidateKind.Trim(), CandidateVersion.Trim(),
                    DestinationKind.Trim(), Destination.Trim(),
                    string.IsNullOrWhiteSpace(TrainingRunId) ? null : TrainingRunId.Trim()), token);
                SelectionMessage = FormatSelection(selection);
                Status = "Selected the candidate; version and destination are shown beside retained evidence and limitations.";
            }
            else if (command == "experiments.open-selection")
            {
                var selection = await _service.OpenSelectionAsync(SelectionId.Trim(), token);
                SelectionMessage = FormatSelection(selection);
                Status = "Opened the persisted synthetic candidate selection.";
            }
            else if (command == "experiments.apply-selection")
            {
                var succeeded = ParseBool(ApplySucceeded, "Destination succeeded");
                var selection = await _service.ApplySelectionAsync(SelectionId.Trim(), new ExperimentApplyRequest(
                    succeeded,
                    string.IsNullOrWhiteSpace(Acknowledgement) ? null : Acknowledgement.Trim(),
                    string.IsNullOrWhiteSpace(ApplyFailureReason) ? null : ApplyFailureReason.Trim()), token);
                SelectionMessage = FormatSelection(selection);
                if (selection.CandidateKind == "model-training")
                {
                    var run = await _service.GetTrainingAsync(selection.TrainingRunId!, token);
                    TrainingRunId = run.TrainingRunId;
                    TrainingMessage = FormatRun(run, "Train run after destination apply");
                }
                Status = selection.State == "applied"
                    ? "Destination acknowledged the applied synthetic candidate."
                    : selection.RolledBack
                        ? "Destination failed and the Train run was rolled back; the serving model was not silently replaced."
                        : "Destination failed; failure state and retained evidence/limitations are shown.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private static string FormatMeasurements(IReadOnlyList<ExperimentMeasurementView> measurements) =>
        string.Join("; ", measurements.Select(m => $"{m.Name}={m.Value} ({m.Label})" + (m.EvidenceRef is null ? "" : $" evidence {m.EvidenceRef}")));

    private static string FormatTrial(ExperimentTrialView trial) =>
        $"{trial.TrialId} · {trial.State} · {trial.Surface} · question '{trial.Question}'\n" +
        $"Model {trial.EffectiveModel} · baseline {trial.Baseline} · inputs {string.Join(", ", trial.SelectedInputs)}\n" +
        $"Settings: {string.Join("; ", trial.Settings.Select(pair => $"{pair.Key}={pair.Value}"))}\n" +
        $"Measurements: {FormatMeasurements(trial.Measurements)}\n" +
        $"Evidence: {string.Join(", ", trial.Evidence)} · Limitations: {string.Join(", ", trial.Limitations)} · Failure: {trial.FailureReason ?? "none"}\n" +
        $"Message: {trial.Message}";

    private static string FormatComparison(ExperimentComparisonView comparison)
    {
        var config = string.Join("\n", comparison.ConfigurationDifferences.Select(d =>
            $"  - {d.Field}: {d.Left} | {d.Right} · {(d.Different ? "different" : "same")}"));
        var results = string.Join("\n", comparison.ResultDifferences.Select(d =>
            $"  - {d.Field}: {d.Left} | {d.Right} · {(d.Different ? "different" : "same")}{(d.Estimated ? " · estimated" : "")}"));
        return $"{comparison.LeftTrialId} vs {comparison.RightTrialId}\n{comparison.Message}\nConfiguration differences:\n{config}\nResult differences:\n{results}\nEstimated measurements: {(comparison.EstimatedMeasurements.Count == 0 ? "none" : string.Join(", ", comparison.EstimatedMeasurements))}";
    }

    private static string FormatRun(TrainingRun run, string prefix)
    {
        var checkpoints = run.Checkpoints.Count == 0
            ? "none"
            : string.Join("; ", run.Checkpoints.Select(c => $"{c.CheckpointId} step {c.Step} artifact {c.ArtifactHash}"));
        var evaluation = run.Evaluation is null ? "none" : FormatEvaluation(run.Evaluation);
        return $"{prefix}: {run.TrainingRunId} · state {run.State} · base {run.BaseModel} ({run.BaseHash}) · method {run.Method} · runtime {run.Runtime}\n" +
               $"Licence evidence {run.LicenceEvidence} · dataset {run.DatasetProvenance} · trainable {string.Join(",", run.TrainableModules)} · frozen {string.Join(",", run.FrozenModules)} · hyperparams {run.HyperparametersJson}\n" +
               $"Checkpoints: {checkpoints}\nEvaluation: {evaluation}\nServing qualified {run.ServingQualified} · promoted {run.Promoted}";
    }

    private static string FormatEvaluation(EvaluationResult evaluation) =>
        $"{evaluation.EvaluationId} · passed {evaluation.Passed} · candidate {evaluation.CandidateScore.ToString(CultureInfo.InvariantCulture)} vs baseline {evaluation.BaselineScore.ToString(CultureInfo.InvariantCulture)} · method {evaluation.Method} · tasks {string.Join(",", evaluation.HeldOutTasks)} · evidence {evaluation.EvidenceRef}";

    private static string FormatSelection(ExperimentSelectionView selection) =>
        $"{selection.SelectionId} · {selection.State} · trial {selection.TrialId} · candidate {selection.CandidateKind} version {selection.CandidateVersion} · destination {selection.Destination} ({selection.DestinationKind})\n" +
        $"Training run {selection.TrainingRunId ?? "none"} · training state {selection.TrainingState ?? "none"} · promoted {selection.TrainingPromoted} · rolledBack {selection.RolledBack}\n" +
        $"Acknowledgement {selection.Acknowledgement ?? "none"} · failure {selection.FailureReason ?? "none"}\n" +
        $"Evidence: {string.Join(", ", selection.Evidence)} · Limitations: {string.Join(", ", selection.Limitations)}\n" +
        $"Message: {selection.Message}";

    private static string[] ParseList(string spec) =>
        spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string[] ParseOptionalList(string spec) => ParseList(spec);

    private static Dictionary<string, string> ParseSettings(string spec)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var index = entry.IndexOf('=');
            if (index <= 0 || index == entry.Length - 1)
                throw new FormatException("Each setting must be key=value.");
            settings[entry[..index].Trim()] = entry[(index + 1)..].Trim();
        }
        if (settings.Count == 0) throw new FormatException("Settings require at least one key=value.");
        return settings;
    }

    private static List<ExperimentMeasurement> ParseMeasurements(string spec, string label)
    {
        var measurements = new List<ExperimentMeasurement>();
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 3) throw new FormatException($"Each {label} measurement must be name|value|measured/estimated|evidenceRef.");
            var estimated = parts[2] switch
            {
                "estimated" => true,
                "measured" => false,
                _ => throw new FormatException("Measurement label must be measured or estimated.")
            };
            var evidenceRef = parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null;
            measurements.Add(new ExperimentMeasurement(parts[0], parts[1], estimated, evidenceRef));
        }
        if (measurements.Count == 0) throw new FormatException($"At least one {label} measurement is required.");
        return measurements;
    }

    private static bool ParseBool(string value, string label) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : throw new FormatException($"{label} must be true or false.");

    private static double ParseDouble(string value, string label) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new FormatException($"{label} must be a number.");

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
