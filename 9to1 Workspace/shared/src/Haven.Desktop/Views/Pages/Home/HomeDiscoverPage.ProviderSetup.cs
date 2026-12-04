using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Home;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// V7 s13.C.1 blank-profile provider selection, hosted in Home's Models destination. It edits a
/// real durable setup draft; an incomplete attempt stays editable and is never presented as a
/// usable picker profile. It does not invent a subscription, a CLI installation or inference
/// readiness that the host cannot report.
/// </summary>
public sealed partial class HomeDiscoverPage
{
    private readonly IHomeModelProviderSetupRepository? _providerSetups;
    private readonly Func<string, bool>? _localArtifactValidator;

    private HomeModelProviderKind _setupKind = HomeModelProviderKind.LocalGgufZip;
    private string _setupName = string.Empty;
    private string _setupArtifactPath = string.Empty;
    private string _setupEndpoint = string.Empty;
    private bool _setupArtifactValidated;
    private bool _setupBusy;
    private string? _setupStatus;
    private string? _setupDraftId;
    private long _setupRevision;

    private bool IsProviderSetupView => _view == "new-profile";

    private bool ProviderSetupSaveAvailable => IsProviderSetupView && !_setupBusy &&
        _providerSetups is not null && _currentProfile is not null &&
        HomeModelProviderSetupEditor.Validate(EvaluateProviderSetup()).Succeeded;

    private bool ProviderSetupValidateAvailable => IsProviderSetupView && !_setupBusy &&
        _setupKind == HomeModelProviderKind.LocalGgufZip && _localArtifactValidator is not null &&
        (_setupArtifactPath?.Trim().Length ?? 0) > 0;

    private bool? ModelProviderSetupActionAvailable(string command) => command switch
    {
        "models.new-profile" => !_disposed && !_work.IsRetiring && _active && !_setupBusy,
        "models.new-profile-provider" => IsProviderSetupView && !_setupBusy,
        "models.new-profile-validate" => ProviderSetupValidateAvailable,
        "models.new-profile-save" => ProviderSetupSaveAvailable,
        "models.new-profile-cancel" => IsProviderSetupView && !_setupBusy,
        _ => null,
    };

    private ValueTask DispatchProviderSetupAsync(string command, object? parameter, CancellationToken token) =>
        new(RunDiscoverAsync(async cancellation =>
        {
            if (_disposed || !_active || _work.IsRetiring) return;
            switch (command)
            {
                case "models.new-profile":
                    _section = "downloaded";
                    _setupKind = HomeModelProviderKind.LocalGgufZip;
                    _setupName = string.Empty;
                    _setupArtifactPath = string.Empty;
                    _setupEndpoint = string.Empty;
                    _setupArtifactValidated = false;
                    _setupBusy = false;
                    _setupStatus = null;
                    _setupDraftId = Guid.NewGuid().ToString("N");
                    _setupRevision = 0;
                    ShowView("new-profile");
                    break;
                case "models.new-profile-provider":
                    if (parameter is string kindName && Enum.TryParse<HomeModelProviderKind>(kindName, out var kind))
                        SelectProviderKind(kind);
                    break;
                case "models.new-profile-validate":
                    ValidateLocalArtifact();
                    break;
                case "models.new-profile-save":
                    await SaveProviderSetupAsync(cancellation);
                    break;
                case "models.new-profile-cancel":
                    _setupBusy = false;
                    ShowView("mine");
                    break;
            }
        }, token));

    private void SelectProviderKind(HomeModelProviderKind kind)
    {
        if (!Enum.IsDefined(kind) || _setupKind == kind) return;
        _setupKind = kind;
        _setupArtifactValidated = false;
        _setupStatus = null;
        RefreshProviderSetup();
    }

    private void ValidateLocalArtifact()
    {
        var path = _setupArtifactPath?.Trim() ?? string.Empty;
        if (path.Length == 0 || _localArtifactValidator is null)
        {
            _setupStatus = "Choose a local artifact and a build that can validate local files.";
            RefreshProviderSetup();
            return;
        }
        _setupArtifactValidated = _localArtifactValidator(path);
        _setupStatus = _setupArtifactValidated
            ? "The selected local artifact was found on this device. Save the setup to enable this profile."
            : "The selected local artifact was not found on this device. The setup stays editable; correct the path and validate again.";
        RefreshProviderSetup();
    }

    private async Task SaveProviderSetupAsync(CancellationToken token)
    {
        if (_providerSetups is null || _currentProfile is null || _setupBusy) return;
        var draftId = _setupDraftId;
        if (string.IsNullOrWhiteSpace(draftId)) return;
        var draft = EvaluateProviderSetup(draftId);
        var decision = HomeModelProviderSetupEditor.Validate(draft);
        if (!decision.Succeeded) { _setupStatus = decision.Explanation; RefreshProviderSetup(); return; }
        _setupBusy = true;
        RefreshProviderSetup();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile(token));
            if (!_active) return;
            if (actor?.ProfileId is not { Length: > 0 } profileId)
            { _setupStatus = "Sign in to a local profile before saving a provider setup."; return; }
            var record = draft with
            {
                StableKey = HomeModelProviderSetupEditor.DraftKey(profileId, draftId),
                ProfileId = profileId,
                Revision = _setupRevision + 1,
            };
            var saved = await AwaitDiscoverSourceAsync(
                _providerSetups.SaveAsync(record, _setupRevision, token));
            if (!_active) return;
            if (saved is null)
            {
                _setupStatus = "The provider setup changed elsewhere. Reopen it and try again.";
                return;
            }
            _setupDraftId = draftId;
            _setupRevision = saved.Revision;
            // The same validation that guards the picker decides which outcome is reported. Only a
            // complete setup is described as picker-eligible; an incomplete one is not.
            _setupStatus = HomeModelProviderSetupEditor.Validate(saved) is { IsComplete: true }
                ? "Setup saved. This profile is complete and can be enabled in the model picker."
                : "Setup saved as an editable attempt. It is not a picker profile until its remaining step is completed.";
        }
        catch (OperationCanceledException) { throw; }
        catch (System.IO.InvalidDataException) { _setupStatus = "The saved provider setup is invalid and was left unchanged."; }
        catch (InvalidOperationException) { _setupStatus = "Provider setup state is unavailable right now."; }
        finally
        {
            _setupBusy = false;
            RefreshProviderSetup();
        }
    }

    private HomeModelProviderSetupDraft EvaluateProviderSetup(string draftId = "pending") =>
        new(HomeModelProviderSetupEditor.DraftKey("pending", draftId), "pending", _setupKind,
            _setupName ?? string.Empty, _setupEndpoint ?? string.Empty, _setupArtifactPath ?? string.Empty,
            string.Empty, string.Empty, false, _setupArtifactValidated, HomeModelProviderConnectionState.Untested, string.Empty, 1);

    private bool TrySetProviderSetupValue(string path, object? value)
    {
        if (!IsProviderSetupView || _setupBusy) return false;
        switch (path)
        {
            case "setup.name": _setupName = value?.ToString() ?? string.Empty; break;
            case "setup.artifact": _setupArtifactPath = value?.ToString() ?? string.Empty;
                _setupArtifactValidated = false; break;
            case "setup.endpoint": _setupEndpoint = value?.ToString() ?? string.Empty; break;
            default: return false;
        }
        _setupStatus = null;
        RefreshProviderSetup();
        return true;
    }

    private void RefreshProviderSetup()
    {
        var visible = IsProviderSetupView;
        var decision = HomeModelProviderSetupEditor.Validate(EvaluateProviderSetup());
        var kind = _setupKind;
        _bindings.Set("setup.visible", visible);
        _bindings.Set("setup.title", HomeModelProviderSetupEditor.Title(kind));
        _bindings.Set("setup.explanation", HomeModelProviderSetupEditor.Description(kind));
        _bindings.Set("setup.guidanceVisible", visible && kind == HomeModelProviderKind.Unsure);
        _bindings.Set("setup.guidanceQuestion", HomeModelProviderSetupEditor.GuidanceQuestion);
        _bindings.Set("setup.credentialNotice", HomeModelProviderSetupEditor.CredentialNotice);
        _bindings.Set("setup.name", _setupName);
        _bindings.Set("setup.nameVisible", visible && kind != HomeModelProviderKind.Unsure);
        _bindings.Set("setup.artifactVisible", visible && kind == HomeModelProviderKind.LocalGgufZip);
        _bindings.Set("setup.artifact", _setupArtifactPath);
        _bindings.Set("setup.artifactValidated", _setupArtifactValidated);
        _bindings.Set("setup.canValidateArtifact", ProviderSetupValidateAvailable);
        _bindings.Set("setup.validateReason", _localArtifactValidator is null
            ? "Local artifact validation is unavailable in this view."
            : (_setupArtifactPath?.Trim().Length ?? 0) == 0
                ? "Choose a GGUF or Zip artifact first."
                : "Validate the selected artifact on this device.");
        _bindings.Set("setup.remoteVisible", visible && kind == HomeModelProviderKind.RemoteServerApiKey);
        _bindings.Set("setup.endpoint", _setupEndpoint);
        _bindings.Set("setup.remoteCredentialReason",
            "The API key belongs in the dedicated secure field, which this build does not expose. " +
            "This setup stores no secret and cannot claim inference readiness yet.");
        _bindings.Set("setup.cloudVisible", visible && kind == HomeModelProviderKind.NineToOneCloud);
        _bindings.Set("setup.cloudReason",
            "No 9to1 Cloud entitlement was reported to this build, so the profile cannot be enabled. The setup remains editable.");
        _bindings.Set("setup.cliVisible", visible && kind == HomeModelProviderKind.CliProvider);
        _bindings.Set("setup.cliReason",
            "No supported CLI provider was reported as installed on this device. Choosing a provider does not install or configure it.");
        _bindings.Set("setup.saveEnabled", ProviderSetupSaveAvailable && decision.Succeeded);
        _bindings.Set("setup.saveReason", _providerSetups is null || _currentProfile is null
            ? "Provider setup storage is unavailable in this view."
            : _setupBusy ? "Wait for the current setup action."
            : decision.Explanation);
        _bindings.Set("setup.status", _setupStatus ?? string.Empty);
        _bindings.Set("setup.hasStatus", !string.IsNullOrWhiteSpace(_setupStatus));
        _bindings.Set("setup.localSelected", kind == HomeModelProviderKind.LocalGgufZip);
        _bindings.Set("setup.remoteSelected", kind == HomeModelProviderKind.RemoteServerApiKey);
        _bindings.Set("setup.cloudSelected", kind == HomeModelProviderKind.NineToOneCloud);
        _bindings.Set("setup.cliSelected", kind == HomeModelProviderKind.CliProvider);
        _bindings.Set("setup.unsureSelected", kind == HomeModelProviderKind.Unsure);
    }
}
