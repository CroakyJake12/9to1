/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Browser/BrowserDownloadTransport.cs, in the Browser layer, which isolates browser state, safety policy, transport, and automation.
 * What: This file owns BrowserDownloadTransport. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Browser capabilities are isolated behind explicit policy boundaries because navigation and automation process untrusted external content.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Net.Http.Headers;
using System.Security.Cryptography;
using Haven.Application;
using Haven.Core;

namespace Haven.Browser;

/// <summary>
/// Represents browser download transport and keeps its related state and behavior together.
/// </summary>
public sealed partial class BrowserDownloadTransport : IBrowserOriginalNativeDownloadTransportSource
{
    /// <summary>
    /// Stores maximum download bytes locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    public const long MaximumDownloadBytes = 250L * 1024 * 1024;

    /// <summary>
    /// Describes a policy-approved native WebView transfer. The WebView writes only to PartialPath; Haven hashes and atomically promotes it to FinalPath after completion.
    /// </summary>
    public sealed record NativeDownloadPlan(
        Guid ActionId,
        string RecordAddress,
        string FileName,
        string FinalPath,
        string PartialPath,
        DateTimeOffset PreparedAt);

    /// <summary>
    /// The actual preparation outcome. A policy refusal is possible only before
    /// allocating or capturing a physical plan; it carries no download authority.
    /// Failed I/O, physical-owner or approval sources are not policy outcomes.
    /// </summary>
    public sealed class NativeDownloadPreparation
    {
        internal NativeDownloadPreparation(NativeDownloadPlan plan) => Plan = plan;
        internal NativeDownloadPreparation(string policyRefusal) => PolicyRefusal = policyRefusal;
        public NativeDownloadPlan? Plan { get; }
        public string? PolicyRefusal { get; }
    }

    /// <summary>
    /// Compatibility preparation contract: a denied policy still raises the same
    /// UnauthorizedAccessException. All paths use one canonical policy/plan owner.
    /// </summary>
    public async Task<NativeDownloadPlan> PrepareNativeDownloadAsync(
        Guid actionId,
        Uri sourceAddress,
        Uri? initiatorAddress,
        string? suggestedFileName,
        string? contentDisposition,
        CancellationToken cancellationToken)
    {
        var result = await PrepareNativeDownloadOutcomeAsync(actionId, sourceAddress, initiatorAddress,
            suggestedFileName, contentDisposition, cancellationToken).ConfigureAwait(false);
        if (result.PolicyRefusal is { } refusal) throw new UnauthorizedAccessException(refusal);
        return result.Plan ?? throw new InvalidOperationException("The original download preparation produced no plan.");
    }

    /// <summary>
    /// Allocates the same confined paths after the same policy checks, while
    /// distinguishing a deliberate pre-admission policy refusal from real faults.
    /// Native callers can terminally withdraw that exact refused response without
    /// retaining a faulted permission decision as an application-shutdown failure.
    /// </summary>
    public async Task<NativeDownloadPreparation> PrepareNativeDownloadOutcomeAsync(
        Guid actionId,
        Uri sourceAddress,
        Uri? initiatorAddress,
        string? suggestedFileName,
        string? contentDisposition,
        CancellationToken cancellationToken)
    {
        if (actionId == Guid.Empty) throw new ArgumentException("A native download requires a non-empty action id.", nameof(actionId));
        ArgumentNullException.ThrowIfNull(sourceAddress);
        if (!sourceAddress.IsAbsoluteUri) throw new ArgumentException("The native download address must be absolute.", nameof(sourceAddress));

        var policyAddress = IsHttpAddress(sourceAddress)
            ? sourceAddress
            : initiatorAddress is not null && IsHttpAddress(initiatorAddress)
                ? initiatorAddress
                : null;
        if (policyAddress is null)
            return new NativeDownloadPreparation("Browser-local downloads require an active HTTP or HTTPS page origin.");
        var assessment = await _policy.AssessAsync(policyAddress, cancellationToken).ConfigureAwait(false);
        if (!assessment.IsAllowed)
            return new NativeDownloadPreparation("Download blocked: " + assessment.Reason);

        if (_originalPhysicalOwner is null)
        {
            Directory.CreateDirectory(_downloadDirectory);
            BrowserDownloadFilePolicy.CleanupStalePartialFiles(_downloadDirectory, DateTimeOffset.UtcNow);
        }
        // A genuine original physical owner validates/pins its exact issued plan below.
        // It alone may provision an explicitly configured missing private child root;
        // an existence check here would prevent that safe first-use path from running.
        ContentDispositionHeaderValue? parsedDisposition = null;
        if (!string.IsNullOrWhiteSpace(contentDisposition))
            ContentDispositionHeaderValue.TryParse(contentDisposition, out parsedDisposition);
        var fileName = BrowserDownloadFilePolicy.SanitizeFileName(suggestedFileName)
                       ?? BrowserDownloadFilePolicy.SanitizeFileName(FileNameFromHeaders(parsedDisposition))
                       ?? BrowserDownloadFilePolicy.SanitizeFileName(Path.GetFileName(sourceAddress.LocalPath))
                       ?? "download.bin";
        var finalPath = BrowserDownloadFilePolicy.AllocateUniquePath(_downloadDirectory, fileName);
        var partialPath = BrowserDownloadFilePolicy.CreatePartialPath(finalPath);
        var originalPlan = new NativeDownloadPlan(
            actionId,
            RecordAddress(sourceAddress, initiatorAddress),
            Path.GetFileName(finalPath),
            finalPath,
            partialPath,
            DateTimeOffset.UtcNow);
        await CaptureOriginalPreparedPlanAsync(originalPlan, cancellationToken).ConfigureAwait(false);
        return new NativeDownloadPreparation(originalPlan);
    }

    /// <summary>
    /// Validates, hashes, and atomically promotes a file written by the native WebView into Haven's Downloads folder.
    /// </summary>
    public async Task<BrowserDownloadRecord> FinalizeNativeDownloadAsync(
        NativeDownloadPlan plan,
        string? contentType,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var plannedFinal = EnsureOwnedNativePath(plan.FinalPath);
        var partialPath = EnsureOwnedNativePath(plan.PartialPath);
        if (!partialPath.StartsWith(plannedFinal + ".haven-download-", StringComparison.OrdinalIgnoreCase)
            || !partialPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The native download partial path is not a 9to1-managed partial.");
        if (!File.Exists(partialPath)) throw new FileNotFoundException("The native download did not produce its expected partial file.", partialPath);

        var completed = false;
        try
        {
            var initialLength = new FileInfo(partialPath).Length;
            if (initialLength > MaximumDownloadBytes)
                throw new InvalidOperationException("The download exceeds 9to1's 250 MB limit.");

            long size = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = new FileStream(
                             partialPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    size += read;
                    if (size > MaximumDownloadBytes)
                        throw new InvalidOperationException("The download exceeded 9to1's 250 MB limit while finalizing.");
                    hash.AppendData(buffer, 0, read);
                }
            }

            var finalPath = File.Exists(plannedFinal) || Directory.Exists(plannedFinal)
                ? BrowserDownloadFilePolicy.AllocateUniquePath(_downloadDirectory, plan.FileName)
                : plannedFinal;
            File.Move(partialPath, finalPath, false);
            completed = true;
            return new BrowserDownloadRecord(
                Guid.NewGuid(),
                plan.ActionId,
                plan.RecordAddress,
                Path.GetFileName(finalPath),
                finalPath,
                size,
                Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
                string.IsNullOrWhiteSpace(contentType) ? null : contentType.Trim(),
                DateTimeOffset.UtcNow);
        }
        finally
        {
            if (!completed) TryDeleteNativePartial(partialPath);
        }
    }

    /// <summary>
    /// Removes a Haven-owned native download partial after rejection, cancellation, interruption, or disposal.
    /// </summary>
    public void AbortNativeDownload(NativeDownloadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var plannedFinal = EnsureOwnedNativePath(plan.FinalPath);
        var partialPath = EnsureOwnedNativePath(plan.PartialPath);
        if (!partialPath.StartsWith(plannedFinal + ".haven-download-", StringComparison.OrdinalIgnoreCase)
            || !partialPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The native download partial path is not a 9to1-managed partial.");
        TryDeleteNativePartial(partialPath);
    }

    private string EnsureOwnedNativePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = Path.GetFullPath(_downloadDirectory);
        var full = Path.GetFullPath(path);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(full), root, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The native download path escaped 9to1's download directory.");
        return full;
    }

    private static string RecordAddress(Uri sourceAddress, Uri? initiatorAddress)
    {
        var record = IsHttpAddress(sourceAddress) ? sourceAddress : initiatorAddress!;
        return record.GetLeftPart(UriPartial.Path);
    }

    private static bool IsHttpAddress(Uri address) =>
        address.IsAbsoluteUri && address.Scheme is "http" or "https" && string.IsNullOrEmpty(address.UserInfo);

    private static void TryDeleteNativePartial(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    /// <summary>
    /// Stores policy locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly IBrowserNavigationPolicy _policy;
    /// <summary>
    /// Stores download directory locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly string _downloadDirectory;

    public BrowserDownloadTransport(IBrowserNavigationPolicy policy, IAppPaths paths,
        IBrowserOriginalNativeDownloadPhysicalOwner? samePhysicalOwner = null)
        : this(policy, ResolveDownloadDirectory(paths), samePhysicalOwner)
    {
    }

    public BrowserDownloadTransport(IBrowserNavigationPolicy policy, string downloadDirectory,
        IBrowserOriginalNativeDownloadPhysicalOwner? samePhysicalOwner = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
        _downloadDirectory = Path.GetFullPath(downloadDirectory);
        _originalPhysicalOwner = samePhysicalOwner;
        samePhysicalOwner?.BindOriginalTransportSource(this);
    }

    /// <summary>
    /// Performs download asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<BrowserDownloadRecord> DownloadAsync(BrowserPendingAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Kind != BrowserActionKind.Download) throw new ArgumentException("The action is not a download.", nameof(action));

        if (_originalPhysicalOwner is not null)
            throw new NotSupportedException("The original pinned native transport requires its actual native execution/completion source.");
        Directory.CreateDirectory(_downloadDirectory);
        BrowserDownloadFilePolicy.CleanupStalePartialFiles(_downloadDirectory, DateTimeOffset.UtcNow);

        await using var lease = await BrowserPinnedHttpTransport.SendAsync(
            _policy,
            new Uri(action.Target, UriKind.Absolute),
            maximumRedirects: 8,
            timeout: TimeSpan.FromMinutes(10),
            cancellationToken).ConfigureAwait(false);
        var response = lease.Response;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumDownloadBytes)
            throw new InvalidOperationException("The download exceeds 9to1's 250 MB limit.");
        return await SaveAsync(action, lease.FinalAddress, response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs save asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<BrowserDownloadRecord> SaveAsync(
        BrowserPendingAction action,
        Uri finalAddress,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var fileName = BrowserDownloadFilePolicy.SanitizeFileName(action.SuggestedFileName)
                       ?? BrowserDownloadFilePolicy.SanitizeFileName(FileNameFromHeaders(response.Content.Headers.ContentDisposition))
                       ?? BrowserDownloadFilePolicy.SanitizeFileName(Path.GetFileName(finalAddress.LocalPath))
                       ?? "download.bin";
        var destination = BrowserDownloadFilePolicy.AllocateUniquePath(_downloadDirectory, fileName);
        var temporary = BrowserDownloadFilePolicy.CreatePartialPath(destination);
        long size = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(
                             temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    size += read;
                    if (size > MaximumDownloadBytes)
                        throw new InvalidOperationException("The download exceeded 9to1's 250 MB limit while streaming.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporary, destination, false);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new BrowserDownloadRecord(
            Guid.NewGuid(),
            action.Id,
            finalAddress.GetLeftPart(UriPartial.Path),
            Path.GetFileName(destination),
            destination,
            size,
            Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
            response.Content.Headers.ContentType?.MediaType,
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Performs the resolve download directory step owned by this component.
    /// </summary>
    private static string ResolveDownloadDirectory(IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile)
            ? Path.Combine(paths.DataDirectory, "Downloads")
            : Path.Combine(profile, "Downloads", "Haven");
    }

    /// <summary>
    /// Performs the file name from headers step owned by this component.
    /// </summary>
    private static string? FileNameFromHeaders(ContentDispositionHeaderValue? disposition)
    {
        var value = disposition?.FileNameStar ?? disposition?.FileName;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim().Trim('"');
    }
}
