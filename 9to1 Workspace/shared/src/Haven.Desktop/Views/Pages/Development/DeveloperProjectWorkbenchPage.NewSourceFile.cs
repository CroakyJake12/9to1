using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private string _newFileName = "Page.cui", _newFileStatus = "";
    private bool _newFileCuiTemplate = true;
    private long _newFileInputRevision;
    public DeveloperSourceFilePublication? OriginalNewSourceFilePublication { get; private set; }
    private bool HasNewFileSlot(string name) => _sourceTabs.Count < DeveloperSourceReviewSession.MaximumOpenDocuments &&
        !_sourceTabs.Any(tab => string.Equals(tab.Path, name, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    private void ChangeNewFileName(string name)
    {
        if (_newFileName == name) return;
        _newFileName = name; _newFileInputRevision = checked(_newFileInputRevision + 1); _newFileStatus = "";
    }
    private bool SetNewFileTemplate(object? value)
    {
        if (value is not bool cui) return false;
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            lock (_gate)
                if (_newFileCuiTemplate != cui)
                { _newFileCuiTemplate = cui; _newFileInputRevision = checked(_newFileInputRevision + 1); _newFileStatus = ""; }
            NotifyOriginal(original);
        });
        return true;
    }
    private bool TryGetNewFileValue(string path, out object? value)
    {
        if (path is not ("NewFileName" or "NewFileCuiTemplate" or "NewFileStatus" or "ShowNewFileStatus" or "CanCreateNewFile" or "CanConfigureNewFile" or "TemplateImportStatus"))
        { value = null; return false; }
        var prepared = DeveloperNewSourceFile.Prepare(_newFileName, _newFileCuiTemplate);
        value = path switch
        {
            "NewFileName" => _newFileName, "NewFileCuiTemplate" => _newFileCuiTemplate,
            "NewFileStatus" => !_manual ? "Create reviewed files from manual project mode. Opening a task does not grant this CREATE action."
                : _manualEditor is null ? "Reviewed file creation is unavailable in this host. Open the project in a configured manual workspace."
                : _project.Root.EnvironmentId != "local" ? "Select a local registered project root to create files here. Remote CREATE is not provided by this owner."
                : !prepared.Succeeded ? prepared.Error!.Message
                : !HasNewFileSlot(_newFileName) ? "Close a saved tab or choose another file name. An existing open tab cannot be replaced by CREATE."
                : _newFileStatus,
            "ShowNewFileStatus" => _newFileStatus.Length > 0 || !prepared.Succeeded ||
                !HasNewFileSlot(_newFileName) || !_manual || _manualEditor is null || _project.Root.EnvironmentId != "local",
            "TemplateImportStatus" => _templateImportStatus,
            "CanCreateNewFile" => IsActionAvailable("dev.create-new-source-file"),
            "CanConfigureNewFile" => _manual && _manualEditor is not null && _project.Root.EnvironmentId == "local" && !_pending,
            _ => null
        };
        return true;
    }

    private ValueTask DispatchNewSourceFileAsync(CancellationToken token)
    {
        long generation, inputRevision; DeveloperNewSourceFile file; DeveloperProjectReference reference;
        lock (_gate)
        {
            if (IsActionAvailable("dev.create-new-source-file") != true) throw new InvalidOperationException("Choose an available project-root file name.");
            file = DeveloperNewSourceFile.Prepare(_newFileName, _newFileCuiTemplate).Value!;
            reference = _project.Reference; generation = _generation; inputRevision = _newFileInputRevision; _pending = true; OriginalNewSourceFilePublication = null;
        }
        Task? settlement = null;
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    token.ThrowIfCancellationRequested();
                    var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                    original.DemandPublication();
                    lock (_gate)
                    {
                        if (project.Reference != reference || _project.Reference != reference || _newFileInputRevision != inputRevision || !HasNewFileSlot(file.RelativePath) ||
                            _newFileName != file.RelativePath || file.TemplateId != (_newFileCuiTemplate ? "cui-page" : "empty-source"))
                            throw new InvalidOperationException("The project, file name or template changed. Open a new request.");
                    }
                    // The Home WRITE request shows this immutable payload; the owner still
                    // checks absence and compares the exact bytes before the atomic no-replace write.
                    var create = await original.AwaitAsync(InvokeOriginalSource(() =>
                        _manualEditor!.TryCreateInteractiveAsync(project, file.RelativePath, file.Text, _businessToken))).ConfigureAwait(false);
                    if (create.Refusal is { } refusal)
                    {
                        await PublishAsync(original, () =>
                        {
                            _newFileStatus = _status = refusal switch
                            {
                                DeveloperSourceCreateRefusal.ExistingEntry => $"{file.RelativePath} already exists. Choose another name.",
                                DeveloperSourceCreateRefusal.WriteDeclined => $"Creation was declined. {file.RelativePath} wasn’t created.",
                                _ => throw new InvalidOperationException("Unknown original CREATE outcome.")
                            };
                        }).ConfigureAwait(false);
                        return;
                    }
                    var hash = create.Sha256 ?? throw new InvalidOperationException("The original CREATE did not return a verified revision.");
                    // Preserve confirmed effect evidence before any later cold-read/presentation
                    // failure. This is a result observation, never a minted Files identity/grant.
                    lock (_gate) OriginalNewSourceFilePublication = new(reference, file.RelativePath, hash, false);
                    // One admitted capture verifies the exact new bytes and supplies the
                    // tree. A second read just to update Explorer would prompt again.
                    var tree = _queueHavenSourceDocument is not null && _manualReader is not null
                        ? await original.AwaitAsync(InvokeOriginalSource(() => _manualReader.CaptureProjectViewsAsync(
                            project, [file.RelativePath], _businessToken, _presentOriginalProjectRead))).ConfigureAwait(false)
                        : null;
                    var writtenText = tree is not null ? tree.Source.Texts[file.RelativePath]
                        : (await original.AwaitAsync(InvokeOriginalSource(() =>
                            _manualEditor!.ReadAsync(project, file.RelativePath, _businessToken))).ConfigureAwait(false)).Text;
                    if (writtenText != file.Text || DeveloperManualSourceEditOwner.Sha256(writtenText) != hash)
                        throw new InvalidOperationException("The file was created but changed before its fresh read. Inspect the current source; no draft was substituted.");
                    lock (_gate) OriginalNewSourceFilePublication = new(reference, file.RelativePath, hash, true);
                    await PublishAsync(original, () =>
                    {
                        if (_project.Reference != reference || !HasNewFileSlot(file.RelativePath))
                            throw new InvalidOperationException("The file was created and verified, but this view changed. Open that existing source from its current project.");
                        if (_queueHavenSourceDocument is { } queue)
                        {
                            if (tree is not null) PublishProjectSource(project, tree);
                            _workbenchExplorer = "files";
                            _newFileStatus = _status = $"Created {file.RelativePath}.";
                            // The normal Haven driver waits for this actual original to settle,
                            // then the new tab independently admits its registered project read.
                            // A verified capture is not a reusable grant or a destination buffer.
                            if (tree is not null && settlement is { } actual &&
                                !queue(project.Reference, file.RelativePath, actual))
                                _newFileStatus = _status =
                                    $"Created {file.RelativePath}. To edit it, open it from the project tree.";
                            return;
                        }
                        StoreSelectedTab(); var group = CurrentSourceTab()?.GroupId ?? "default";
                        // This Guid selects a view buffer only. Files identity is not invented.
                        var tab = new SourceTab(Guid.NewGuid(), file.RelativePath, null,
                            new(writtenText, writtenText, writtenText, "", hash, "", 1, -1, false))
                            { IsPinned = true, IsPreview = false, GroupId = group };
                        _sourceTabs.Add(tab); _project = project; SelectTab(tab); _projectEntries = null;
                        _newFileStatus = "The file was created through Home CREATE approval, cold-read and opened. Further edits use the normal draft, Undo, review and recovery workflow.";
                        _status = _newFileStatus;
                    }).ConfigureAwait(false);
                    await SaveCleanSessionAsync(original, project, token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () =>
                        {
                            _newFileStatus = OriginalNewSourceFilePublication is { } published && published.Project == reference && published.RelativePath == file.RelativePath
                                ? $"Created {file.RelativePath}, but couldn’t refresh or open it."
                                : error is UnauthorizedAccessException ? "File wasn’t created. Approval was declined or expired."
                                : "File couldn’t be created. See Output for details.";
                            _status = _newFileStatus + " " + error.Message;
                        }).ConfigureAwait(false); }
                        catch (Exception publication) { original.Retain(publication); }
                }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }, actual => settlement = actual));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
}
