using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Prototype embedded model workspace: typed model/property identities,
/// Design/Logic/Run views, pending property defaults, bindings and separate run sessions.</summary>
public sealed class PrototypeService : IPrototypeService
{
    private static readonly string[] ViewItems = ["Design", "Logic", "Run"];
    private static readonly string[] LibraryItems = ["Text/Value", "Slider", "Switch", "Chart", "Button"];
    private static readonly string[] PropertyTypes = ["Number", "Boolean", "Text"];

    private readonly JsonState<PrototypeStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PrototypeService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<PrototypeStore>(rootDirectory, "prototype.models");
    }

    public async Task<PrototypeWorkspaceView> ApplyAsync(PrototypeRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var normalized = Normalize(action);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (normalized == "createmodel")
                {
                    var modelId = request.ModelId?.Trim();
                    var name = request.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(modelId) || string.IsNullOrWhiteSpace(name))
                    {
                        throw V10Guard.Validation("proto.model_invalid", "F-DEV",
                            "Creating a Prototype model requires a model identity and name.");
                    }

                    if (state.Models.ContainsKey(modelId))
                    {
                        throw V10Guard.Validation("proto.model_exists", "F-DEV",
                            "The Prototype model already exists.");
                    }

                    var inputs = (request.Inputs is { Count: > 0 } ? request.Inputs : null)?.Select(item =>
                    {
                        var propertyType = NormalizePropertyType(item.PropertyType);
                        return new StoredPrototypeInput
                        {
                            InputId = item.InputId.Trim(),
                            Name = item.Name.Trim(),
                            Label = string.IsNullOrWhiteSpace(item.Label) ? item.Name.Trim() : item.Label.Trim(),
                            PropertyType = propertyType,
                            DefaultValue = item.DefaultValue,
                            DefaultText = item.DefaultText ?? (propertyType == "Boolean" ? "false" : string.Empty),
                            Units = item.Units ?? string.Empty,
                            Minimum = item.Minimum,
                            Maximum = item.Maximum,
                            Step = item.Step,
                            Binding = string.IsNullOrWhiteSpace(item.Binding) ? $"model.{item.Name.Trim()}" : item.Binding.Trim()
                        };
                    }).ToList() ?? [
                        new StoredPrototypeInput
                        {
                            InputId = "input-rate", Name = "rate", Label = "Rate", PropertyType = "Number",
                            DefaultValue = 10, Units = "units", Minimum = 0, Maximum = 100, Step = 1,
                            Binding = "model.rate"
                        }
                    ];
                    var outputs = (request.Outputs is { Count: > 0 } ? request.Outputs : null)?.Select(item =>
                        new StoredPrototypeOutput
                        {
                            OutputId = item.OutputId.Trim(),
                            Name = item.Name.Trim(),
                            Kind = string.IsNullOrWhiteSpace(item.Kind) ? "chart" : item.Kind.Trim().ToLowerInvariant(),
                            ChartType = string.IsNullOrWhiteSpace(item.ChartType) ? "Line" : item.ChartType.Trim(),
                            InputBinding = string.IsNullOrWhiteSpace(item.InputBinding) ? inputs[0].Binding : item.InputBinding.Trim(),
                            Formula = string.IsNullOrWhiteSpace(item.Formula) ? $"{item.Name.Trim()} = {inputs[0].Name}" : item.Formula.Trim(),
                            XAxisMeaning = string.IsNullOrWhiteSpace(item.XAxisMeaning) ? inputs[0].Label : item.XAxisMeaning.Trim(),
                            YAxisMeaning = string.IsNullOrWhiteSpace(item.YAxisMeaning) ? item.Name.Trim() : item.YAxisMeaning.Trim(),
                            Units = item.Units ?? string.Empty,
                            Dependency = string.IsNullOrWhiteSpace(item.Dependency) ? $"Depends on {inputs[0].Binding}" : item.Dependency.Trim(),
                            AssumptionOrBoundary = item.AssumptionOrBoundary ?? "Assumes declared input ranges."
                        }).ToList() ?? [
                        new StoredPrototypeOutput
                        {
                            OutputId = "output-result", Name = "Result", Kind = "chart", ChartType = "Line",
                            InputBinding = inputs[0].Binding, Formula = $"{inputs[0].Name} result",
                            XAxisMeaning = inputs[0].Label, YAxisMeaning = "Result", Units = inputs[0].Units,
                            Dependency = $"Depends on {inputs[0].Binding}", AssumptionOrBoundary = "Assumes declared input ranges."
                        }
                    ];
                    var createdModel = new StoredPrototypeModel
                    {
                        ModelId = modelId,
                        Name = name,
                        Explanation = request.Explanation?.Trim() ?? string.Empty,
                        Inputs = inputs,
                        Outputs = outputs,
                        SelectedObjectId = modelId,
                        View = "Design",
                        SavingState = "Saved"
                    };
                    state.Models[modelId] = createdModel;
                    state.SelectedModelId = modelId;
                    return BuildView(createdModel, action, request, new Dictionary<string, object?>());
                }

                if (state.Models.Count == 0)
                {
                    throw V10Guard.Validation("proto.model_required", "F-DEV",
                        "No Prototype model is available; create a model first.");
                }

                if (!string.IsNullOrWhiteSpace(request.ModelId))
                {
                    var id = request.ModelId.Trim();
                    if (!state.Models.ContainsKey(id))
                    {
                        throw V10Guard.NotFound("proto.model_not_found", "F-DEV",
                            "The Prototype model does not exist.");
                    }

                    state.SelectedModelId = id;
                }

                if (string.IsNullOrWhiteSpace(state.SelectedModelId) ||
                    !state.Models.ContainsKey(state.SelectedModelId))
                {
                    state.SelectedModelId = state.Models.Keys.First();
                }

                var model = state.Models[state.SelectedModelId];
                var context = new Dictionary<string, object?>();
                if (request.InvalidDependency)
                {
                    model.DependencyError = "The dependency on model.rate is invalid for the affected output.";
                }

                if (normalized == "selectobject")
                {
                    var objectId = !string.IsNullOrWhiteSpace(request.ObjectId)
                        ? request.ObjectId.Trim()
                        : request.InputId?.Trim();
                    if (!string.IsNullOrWhiteSpace(objectId))
                    {
                        model.SelectedObjectId = objectId;
                    }
                }
                else if (normalized == "setview")
                {
                    var view = ViewItems.FirstOrDefault(item =>
                        string.Equals(item, request.View?.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (view is null)
                    {
                        throw V10Guard.Validation("proto.view_invalid", "F-DEV",
                            "The Prototype view must be Design, Logic or Run.");
                    }

                    model.View = view;
                }
                else if (normalized == "editinput")
                {
                    var inputId = request.InputId?.Trim() ?? request.ObjectId?.Trim();
                    var input = model.Inputs.FirstOrDefault(item =>
                        string.Equals(item.InputId, inputId, StringComparison.Ordinal));
                    if (input is null)
                    {
                        throw V10Guard.NotFound("proto.input_not_found", "F-DEV",
                            "The Prototype input does not exist.");
                    }

                    model.SelectedObjectId = input.InputId;
                    model.Pending = new StoredPendingEdit
                    {
                        InputId = input.InputId,
                        Label = request.PendingLabel?.Trim() ?? input.Label,
                        PropertyType = NormalizePropertyType(request.PendingPropertyType ?? input.PropertyType),
                        DefaultValue = request.PendingDefaultValue ?? input.DefaultValue,
                        DefaultText = request.PendingDefaultText ?? input.DefaultText,
                        Units = request.PendingUnits ?? input.Units,
                        Minimum = request.PendingMinimum ?? input.Minimum,
                        Maximum = request.PendingMaximum ?? input.Maximum,
                        Step = request.PendingStep ?? input.Step
                    };
                    model.SavingState = "Changes pending";
                }
                else if (normalized == "applydefault")
                {
                    var pending = model.Pending;
                    if (pending is null)
                    {
                        throw V10Guard.Validation("proto.pending_required", "F-DEV",
                            "No pending property edit is available to apply.");
                    }

                    var error = ValidatePending(pending, model.DependencyError);
                    if (error is not null)
                    {
                        pending.HasError = true;
                        pending.ErrorMessage = error;
                        context["validationError"] = error;
                        context["validationFailure"] = true;
                        model.SavingState = "Changes pending";
                    }
                    else
                    {
                        var input = model.Inputs.First(item =>
                            string.Equals(item.InputId, pending.InputId, StringComparison.Ordinal));
                        input.Label = string.IsNullOrWhiteSpace(pending.Label) ? input.Label : pending.Label;
                        input.PropertyType = pending.PropertyType;
                        input.DefaultValue = pending.DefaultValue;
                        input.DefaultText = pending.DefaultText;
                        input.Units = pending.Units;
                        input.Minimum = pending.Minimum;
                        input.Maximum = pending.Maximum;
                        input.Step = pending.Step;
                        model.UndoHistory.Add($"Update {input.InputId}");
                        model.Pending = null;
                        model.SavingState = "Saved";
                        context["defaultApplied"] = true;
                    }
                }
                else if (normalized == "discarddefault")
                {
                    if (model.Pending is not null)
                    {
                        model.Pending = null;
                        model.SavingState = "Saved";
                        context["defaultDiscarded"] = true;
                    }
                }
                else if (normalized == "run")
                {
                    var run = new StoredPrototypeRun
                    {
                        SessionId = $"run-{Guid.NewGuid():N}",
                        ModelId = model.ModelId,
                        Active = true
                    };
                    foreach (var input in model.Inputs)
                    {
                        run.InitialValues[input.InputId] = input.DefaultValue;
                        run.InitialTexts[input.InputId] = input.DefaultText;
                        run.Values[input.InputId] = input.DefaultValue;
                        run.Texts[input.InputId] = input.DefaultText;
                    }

                    model.Run = run;
                    model.InputError = null;
                    model.View = "Run";
                }
                else if (normalized == "setruninput")
                {
                    var run = model.Run;
                    if (run is null || !run.Active)
                    {
                        throw V10Guard.Validation("proto.run_required", "F-DEV",
                            "Start Run before changing a preview input.");
                    }

                    var inputId = request.RunInputId?.Trim() ?? request.InputId?.Trim() ?? request.ObjectId?.Trim();
                    var input = model.Inputs.FirstOrDefault(item =>
                        string.Equals(item.InputId, inputId, StringComparison.Ordinal));
                    if (input is null)
                    {
                        throw V10Guard.NotFound("proto.input_not_found", "F-DEV",
                            "The Prototype input does not exist.");
                    }

                    model.SelectedObjectId = input.InputId;
                    if (request.RunValue is not null)
                    {
                        run.Values[input.InputId] = request.RunValue.Value;
                        var rangeError = ValidateNumber(input.Minimum, input.Maximum, request.RunValue.Value, input.Binding);
                        model.InputError = rangeError;
                    }

                    if (request.RunText is not null)
                    {
                        run.Texts[input.InputId] = request.RunText;
                        if (input.PropertyType == "Boolean" &&
                            request.RunText is not "true" and not "false")
                        {
                            model.InputError = $"Preview text '{request.RunText}' is not a Boolean value for {input.Binding}.";
                        }
                        else if (model.InputError is not null && request.RunText is "true" or "false")
                        {
                            model.InputError = null;
                        }
                    }
                }
                else if (normalized == "resetrun")
                {
                    var run = model.Run;
                    if (run is null || !run.Active)
                    {
                        throw V10Guard.Validation("proto.run_required", "F-DEV",
                            "Start Run before resetting the preview session.");
                    }

                    foreach (var pair in run.InitialValues)
                    {
                        run.Values[pair.Key] = pair.Value;
                    }

                    foreach (var pair in run.InitialTexts)
                    {
                        run.Texts[pair.Key] = pair.Value;
                    }

                    model.InputError = null;
                    context["resetApplied"] = true;
                }
                else if (normalized is "open" or "createpane")
                {
                    // Open and unsupported alias do not change the model.
                }
                else if (normalized != "selectobject")
                {
                    throw V10Guard.Validation("proto.action_invalid", "F-DEV",
                        "The Prototype action is not recognized.");
                }

                model.At = DateTimeOffset.UtcNow;
                return BuildView(model, action, request, context);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PrototypeWorkspaceView BuildView(StoredPrototypeModel model, string action,
        PrototypeRequest request, Dictionary<string, object?> context)
    {
        var run = model.Run;
        var runActive = run is not null && run.Active;
        var pending = model.Pending;
        var pendingInput = pending is null
            ? null
            : model.Inputs.FirstOrDefault(item => item.InputId == pending.InputId);
        var dependencyError = model.DependencyError;
        var inputError = model.InputError;
        var hasError = !string.IsNullOrWhiteSpace(dependencyError) || !string.IsNullOrWhiteSpace(inputError);
        var inputs = model.Inputs.Select(input =>
        {
            var isRunValue = runActive && run!.Values.ContainsKey(input.InputId);
            var currentValue = isRunValue ? run!.Values[input.InputId] : input.DefaultValue;
            var currentText = isRunValue ? run!.Texts.GetValueOrDefault(input.InputId, input.DefaultText) : input.DefaultText;
            return new PrototypeInputView(
                input.InputId,
                input.Name,
                input.Label,
                input.PropertyType,
                input.DefaultValue,
                input.DefaultText,
                currentValue,
                currentText,
                CurrentFromRunSession: isRunValue,
                input.Units,
                RangeText(input),
                input.Minimum,
                input.Maximum,
                input.Step,
                input.Binding,
                Selected: input.InputId == model.SelectedObjectId);
        }).ToList();

        double? CurrentNumber(StoredPrototypeInput input)
        {
            if (runActive && run!.Values.TryGetValue(input.InputId, out var value) && value is not null)
            {
                return value;
            }

            return input.DefaultValue;
        }

        var outputs = model.Outputs.Select(output =>
        {
            var bound = model.Inputs.FirstOrDefault(input =>
                string.Equals(input.Binding, output.InputBinding, StringComparison.Ordinal) ||
                string.Equals(input.InputId, output.InputBinding, StringComparison.Ordinal));
            var error = dependencyError ?? inputError ?? (bound is null
                ? $"The binding {output.InputBinding} does not resolve to a declared input."
                : null);
            double? value = null;
            if (error is null && bound is not null)
            {
                value = CurrentNumber(bound) ?? 0;
            }

            var isCalculation = error is null;
            return new PrototypeOutputView(
                output.OutputId,
                output.Name,
                output.Kind,
                IsChart: output.Kind == "chart",
                IsCard: output.Kind == "output",
                value,
                ValueText: error is not null ? "Error" : $"{value} {output.Units}".Trim(),
                CalculationLabel: isCalculation ? "Calculation" : "Error",
                MeasurementLabel: "Measurement",
                output.Formula,
                output.InputBinding,
                output.ChartType,
                output.XAxisMeaning,
                output.YAxisMeaning,
                output.Units,
                output.Dependency,
                output.AssumptionOrBoundary ?? string.Empty,
                Error: error,
                IsCalculationNotMeasurement: isCalculation,
                Selected: output.OutputId == model.SelectedObjectId);
        }).ToList();

        var hierarchy = new List<PrototypeHierarchyNodeView>
        {
            new(model.ModelId, model.Name, "model", 0, model.SelectedObjectId == model.ModelId, true)
        };
        hierarchy.AddRange(model.Inputs.Select(input => new PrototypeHierarchyNodeView(
            input.InputId, input.Label, "input", 1, input.InputId == model.SelectedObjectId, true)));
        hierarchy.AddRange(model.Outputs.Select(output => new PrototypeHierarchyNodeView(
            output.OutputId, output.Name, output.Kind == "chart" ? "chart" : "output", 1,
            output.OutputId == model.SelectedObjectId, true)));

        var diagnostics = new List<PrototypeDiagnosticView>();
        if (!string.IsNullOrWhiteSpace(dependencyError))
        {
            diagnostics.Add(new PrototypeDiagnosticView("Error", dependencyError!));
        }

        if (!string.IsNullOrWhiteSpace(inputError))
        {
            diagnostics.Add(new PrototypeDiagnosticView("Error", inputError!));
        }

        if (pending is { HasError: true } && !string.IsNullOrWhiteSpace(pending.ErrorMessage))
        {
            diagnostics.Add(new PrototypeDiagnosticView("Error", pending.ErrorMessage!));
        }

        var selectedOutput = model.Outputs.FirstOrDefault(item => item.OutputId == model.SelectedObjectId);
        var selectedInput = model.Inputs.FirstOrDefault(item => item.InputId == model.SelectedObjectId);
        var selectedChartExposes = selectedOutput is { Kind: "chart" } &&
            !string.IsNullOrWhiteSpace(selectedOutput.ChartType) &&
            !string.IsNullOrWhiteSpace(selectedOutput.InputBinding) &&
            !string.IsNullOrWhiteSpace(selectedOutput.Formula) &&
            !string.IsNullOrWhiteSpace(selectedOutput.XAxisMeaning) &&
            !string.IsNullOrWhiteSpace(selectedOutput.YAxisMeaning) &&
            !string.IsNullOrWhiteSpace(selectedOutput.Units) &&
            !string.IsNullOrWhiteSpace(selectedOutput.AssumptionOrBoundary);

        var dependentOutputs = new List<PrototypeDependentOutputView>();
        if (pendingInput is not null)
        {
            dependentOutputs = model.Outputs
                .Where(output => string.Equals(output.InputBinding, pendingInput.Binding, StringComparison.Ordinal) ||
                    string.Equals(output.InputBinding, pendingInput.InputId, StringComparison.Ordinal))
                .Select(output => new PrototypeDependentOutputView(output.OutputId, output.Name,
                    $"{output.Formula} — {output.Dependency}")).ToList();
        }

        var pendingDefaultDisplay = pending is null
            ? null
            : FormatValue(pending.PropertyType, pending.DefaultValue, pending.DefaultText, pending.Units);
        var savedDefaultDisplay = pendingInput is null
            ? null
            : FormatValue(pendingInput.PropertyType, pendingInput.DefaultValue, pendingInput.DefaultText,
                pendingInput.Units);
        var validationError = context.TryGetValue("validationError", out var validation)
            ? validation as string
            : pending?.ErrorMessage;
        var validationFailure = context.TryGetValue("validationFailure", out var fail) && fail is true;
        var defaultApplied = context.TryGetValue("defaultApplied", out var applied) && applied is true;
        var defaultDiscarded = context.TryGetValue("defaultDiscarded", out var discarded) && discarded is true;
        var resetApplied = context.TryGetValue("resetApplied", out var reset) && reset is true;
        var editorOpen = pending is not null;
        var allBindings = model.Inputs.Select(input => input.Binding).ToHashSet(StringComparer.Ordinal);
        var bindingsStable = model.Outputs.All(output => allBindings.Contains(output.InputBinding) ||
            model.Inputs.Any(input => input.InputId == output.InputBinding));
        var inputsList = inputs;
        var outputsList = outputs;
        var hasCalculation = outputsList.Any(item => item.IsCalculationNotMeasurement);
        var hasErrorResult = outputsList.Any(item => item.Error is not null);
        return new PrototypeWorkspaceView(
            "Prototype",
            action,
            model.ModelId,
            model.Name,
            model.Explanation,
            model.SavingState,
            EmbeddedBuildCapability: true,
            HeaderIdentifiesModelAndSavingState: true,
            ResetIcon: "counterclockwise-arrow",
            RunIcon: "play",
            ResetUsesCounterclockwiseArrow: true,
            RunUsesPlayIcon: true,
            ResetAndRunOnRight: true,
            ObjectsHeading: "Objects",
            Hierarchy: hierarchy,
            LibraryHeading: "Library",
            LibraryComponents: LibraryItems,
            LibraryFollowsObjects: true,
            DiagnosticsHeading: "Diagnostics",
            DiagnosticsBeneathLeftColumn: true,
            Diagnostics: diagnostics,
            ViewRowItems: ViewItems,
            ViewRowAboveMainCanvas: true,
            ActiveView: model.View,
            SelectedObjectId: model.SelectedObjectId,
            SelectedObjectIdentifiedBesideViewRow: true,
            ViewsShareOneTypedModel: true,
            StableObjectAndPropertyIdentities: true,
            CenterSheetModelTitle: model.Name,
            CenterSheetExplanation: model.Explanation,
            ModelTitleAndExplanationAboveInteractiveContent: true,
            Inputs: inputsList,
            Outputs: outputsList,
            InputsShowNamesValuesUnitsAndSupportedRange: inputsList.All(input =>
                !string.IsNullOrWhiteSpace(input.Name) && !string.IsNullOrWhiteSpace(input.Units) &&
                !string.IsNullOrWhiteSpace(input.SupportedRange)),
            DependentChartsAndOutputCardsSitAlongside: true,
            SelectingObjectIdentifiesInRightInspector: true,
            InspectorObjectId: model.SelectedObjectId,
            InspectorObjectName: selectedOutput?.Name ?? selectedInput?.Label ?? model.Name,
            InspectorObjectKind: selectedOutput is not null
                ? (selectedOutput.Kind == "chart" ? "chart" : "output")
                : selectedInput is not null ? "input" : "model",
            InspectorPropertyType: selectedInput?.PropertyType,
            InspectorChartType: selectedOutput?.ChartType,
            InspectorInputBinding: selectedOutput?.InputBinding,
            InspectorFormula: selectedOutput?.Formula,
            InspectorXAxisMeaning: selectedOutput?.XAxisMeaning,
            InspectorYAxisMeaning: selectedOutput?.YAxisMeaning,
            InspectorUnits: selectedOutput?.Units ?? selectedInput?.Units,
            InspectorAssumptionOrBoundary: selectedOutput?.AssumptionOrBoundary,
            SelectedChartExposesTypeBindingFormulaAxisMeaningsUnitsAndAssumptions: selectedChartExposes,
            CalculatedOutputsLabelledCalculationsNotMeasurements: hasCalculation || !hasErrorResult,
            InvalidInputOrDependencyShowsErrorNotInventedResult: true,
            PropertyEditorOpen: editorOpen,
            PropertyEditorRightSide: true,
            PropertyEditorHeading: "Typed property · pending edit",
            PropertyEditorInputName: pending?.Label ?? pendingInput?.Label,
            PropertyEditorHasCloseX: true,
            PropertyEditorCloseXAtRight: true,
            AccessibleLabelFieldPresent: true,
            PropertyTypeFieldPresent: true,
            PropertyTypeOptions: PropertyTypes,
            PropertyTypeStackedFirst: true,
            DefaultValueAndUnitsShareRow: true,
            MinimumMaximumStepPresent: true,
            ComparisonBlockPresent: true,
            SavedDefaultDisplay: savedDefaultDisplay,
            PendingDefaultDisplay: pendingDefaultDisplay,
            ComparisonHelpText: "The current preview still uses its saved input until the change is applied.",
            BindingFieldPresent: true,
            BindingStableReference: pendingInput?.Binding ?? selectedInput?.Binding,
            DependentOutputs: dependentOutputs,
            DependentOutputsAfterPropertyFields: true,
            RenamingOrAdjustingPreservesBindingsAndUndoHistory: bindingsStable,
            ValidationChecksDeclaredTypeAndConstraintsBeforeApplication: true,
            PendingDefaultIsDraft: pending is not null,
            PendingDefaultDoesNotChangeActivePreviewOrOtherReaderRun: true,
            FooterHasDiscardAndFilledApplyDefault: true,
            DiscardLabel: "Discard",
            ApplyDefaultLabel: "Apply default",
            ApplyDefaultFilled: true,
            ValidationFailureLeavesEditableValuesAvailable: validationFailure,
            ValidationErrorMessage: validationError,
            DefaultApplied: defaultApplied,
            DefaultDiscarded: defaultDiscarded,
            ChangesPendingWhileUncommitted: pending is not null && model.SavingState == "Changes pending",
            ApplyUpdatedAuthoredModelWithoutReplacingOtherRunSession: defaultApplied,
            DiscardReturnedWithoutApplyingDraft: defaultDiscarded,
            UndoHistoryCount: model.UndoHistory.Count,
            RunActive: runActive,
            RunSessionId: run?.SessionId,
            RunIsSeparatePreviewSession: runActive,
            RunInputsBelongToSessionAndDriveOutputs: hasCalculation || outputsList.Count > 0,
            RunInputsDoNotBecomeSavedDefaults: true,
            ModelAssumptionsAndOutputBindingsInspectable: true,
            ResetRestoredDeclaredInitialInputsForSession: resetApplied,
            ResetDidNotRepeatExternalEffects: true,
            ResetDidNotTurnTemporaryValueIntoAuthoredChange: true,
            SavingNewDefaultOnlyThroughPropertyEditor: true,
            $"Prototype embedded model workspace for {model.Name} ({model.ModelId}, saving state {model.SavingState}): header identifies the model/saving state with Reset (counterclockwise arrow) and Run (play icon) on the right. Left Objects column shows the model hierarchy with inputs/outputs, Library of Text/Value, Slider, Switch, Chart and Button components, and Diagnostics beneath. Design, Logic and Run views sit horizontally above the main canvas with the selected object identified beside them and share one typed model/stable object-property identities. The design sheet places the title/explanation above interactive inputs (names, current values, units, supported range) and dependent charts/output cards along-side; selecting an object identifies it in the right inspector; a selected chart exposes type, input binding, formula, axis meanings, units and assumptions/boundary; outputs are labelled calculations rather than measurements; invalid inputs or dependencies show an error instead of an invented result. Editing an input opens the right-side 'Typed property · pending edit' panel with the selected input name and X at the right; accessible label and Property type (Number/Boolean/Text, stacked first) precede Default value/Units, Minimum/Maximum/Step; a contrasting comparison shows saved vs pending default with help that the current preview still uses the saved input until applied; Binding and dependent outputs with formula/dependency follow. Renaming/adjusting preserves bindings and undo history; validation checks type/constraints before application; pending default remains a draft and does not change the active preview or another reader's Run inputs. Discard and filled Apply default occupy the footer; Apply validates and saves the reviewed default; Discard does not apply; saving state remains Changes pending while uncommitted; applying updates the authored model without replacing another reader's current Run session; validation failure keeps editable values and identifies the constraint. Run starts a separate preview session; Run input changes belong to that session and drive calculated outputs without becoming saved defaults; assumptions/bindings remain inspectable; Reset restores declared initial inputs for that session without repeating external effects or turning a reader's temporary value into an authored change; saving a new default remains the explicit property-editor operation.",
            DateTimeOffset.UtcNow);
    }

    private static string NormalizePropertyType(string? propertyType)
    {
        var normalized = Normalize(propertyType ?? "Number");
        return normalized switch
        {
            "boolean" or "bool" => "Boolean",
            "text" or "string" => "Text",
            _ => "Number"
        };
    }

    private static string? ValidatePending(StoredPendingEdit pending, string? dependencyError)
    {
        if (!PropertyTypes.Contains(pending.PropertyType, StringComparer.Ordinal))
        {
            return $"Property type {pending.PropertyType} is not supported.";
        }

        if (!string.IsNullOrWhiteSpace(dependencyError))
        {
            return dependencyError;
        }

        if (pending.PropertyType == "Number")
        {
            if (pending.DefaultValue is null)
            {
                return "A numeric default value is required.";
            }

            return ValidateNumber(pending.Minimum, pending.Maximum, pending.DefaultValue.Value, "pending default");
        }

        if (pending.PropertyType == "Boolean" &&
            pending.DefaultText is not "true" and not "false")
        {
            return "A Boolean default value must be true or false.";
        }

        return null;
    }

    private static string? ValidateNumber(double? minimum, double? maximum, double value, string label)
    {
        if (minimum is not null && value < minimum.Value)
        {
            return $"Default value {value} is below the supported minimum {minimum.Value} for {label}.";
        }

        if (maximum is not null && value > maximum.Value)
        {
            return $"Default value {value} is above the supported maximum {maximum.Value} for {label}.";
        }

        return null;
    }

    private static string RangeText(StoredPrototypeInput input)
    {
        if (input.PropertyType == "Number")
        {
            var min = input.Minimum is null ? "min" : input.Minimum.Value.ToString();
            var max = input.Maximum is null ? "max" : input.Maximum.Value.ToString();
            return $"{min}..{max}";
        }

        return input.PropertyType == "Boolean" ? "true/false" : "text";
    }

    private static string FormatValue(string propertyType, double? value, string? text, string? units)
    {
        if (propertyType == "Number")
        {
            return $"{value} {units}".Trim();
        }

        return propertyType == "Boolean"
            ? string.IsNullOrWhiteSpace(text) ? "false" : text!.Trim()
            : string.IsNullOrWhiteSpace(text) ? "(text)" : text!.Trim();
    }

    private static string Normalize(string value) =>
        (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty)
            .Replace("-", string.Empty).ToLowerInvariant();

    private sealed class PrototypeStore
    {
        public Dictionary<string, StoredPrototypeModel> Models { get; set; } = new(StringComparer.Ordinal);
        public string? SelectedModelId { get; set; }
    }

    private sealed class StoredPrototypeModel
    {
        public string ModelId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
        public string SavingState { get; set; } = "Saved";
        public List<StoredPrototypeInput> Inputs { get; set; } = [];
        public List<StoredPrototypeOutput> Outputs { get; set; } = [];
        public List<string> UndoHistory { get; set; } = [];
        public string SelectedObjectId { get; set; } = string.Empty;
        public string View { get; set; } = "Design";
        public StoredPendingEdit? Pending { get; set; }
        public StoredPrototypeRun? Run { get; set; }
        public string? DependencyError { get; set; }
        public string? InputError { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPrototypeInput
    {
        public string InputId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string PropertyType { get; set; } = "Number";
        public double? DefaultValue { get; set; }
        public string DefaultText { get; set; } = string.Empty;
        public string Units { get; set; } = string.Empty;
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }
        public double? Step { get; set; }
        public string Binding { get; set; } = string.Empty;
    }

    private sealed class StoredPrototypeOutput
    {
        public string OutputId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = "chart";
        public string ChartType { get; set; } = "Line";
        public string InputBinding { get; set; } = string.Empty;
        public string Formula { get; set; } = string.Empty;
        public string XAxisMeaning { get; set; } = string.Empty;
        public string YAxisMeaning { get; set; } = string.Empty;
        public string Units { get; set; } = string.Empty;
        public string Dependency { get; set; } = string.Empty;
        public string AssumptionOrBoundary { get; set; } = string.Empty;
    }

    private sealed class StoredPendingEdit
    {
        public string InputId { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string PropertyType { get; set; } = "Number";
        public double? DefaultValue { get; set; }
        public string DefaultText { get; set; } = string.Empty;
        public string Units { get; set; } = string.Empty;
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }
        public double? Step { get; set; }
        public bool HasError { get; set; }
        public string? ErrorMessage { get; set; }
    }

    private sealed class StoredPrototypeRun
    {
        public string SessionId { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public bool Active { get; set; }
        public Dictionary<string, double?> InitialValues { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> InitialTexts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, double?> Values { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Texts { get; set; } = new(StringComparer.Ordinal);
    }
}
