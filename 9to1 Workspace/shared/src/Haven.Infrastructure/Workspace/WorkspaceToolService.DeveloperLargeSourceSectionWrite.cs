using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Haven.Application;
using HavenOS.Home.Core;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IOriginalLargeSourceSectionPublisher
    {
        public Task<string> ApplyOriginalLargeSourceSectionAsync(DeveloperExactFileReadBinding exact,
            IDeveloperProjectOriginalReadAdmission content, DeveloperLargeSourceSectionReview review,
            HomeOriginalLargeSourceWriteEntry settledWrite, CancellationToken token)
        {
            if (!IsIssuedOriginalLargeSourceReview(exact, content, review) || !_largeReviews.TryGetValue(review, out var held) ||
                admissions is not IDeveloperExactFileContentAdmissionSource contentClaims)
                throw new UnauthorizedAccessException("The same original exact-file review and native source owner are required.");
            var physical = held.Target.Root.Physical;
            return Start(physical, async () =>
            {
                await CheckRootReadAsync(physical, exact.Selection, exact.MetadataRead, token).ConfigureAwait(false);
                await Observe(physical, () => contentClaims.ValidateExactFileContentAdmissionAsync(exact, content, token)).ConfigureAwait(false);
                await Observe(physical, () => settledWrite.DemandStageAsync(exact, review, token)).ConfigureAwait(false);
                return await Observe(physical, () => held.Target.PublishOriginalLargeSectionAsync(
                    this, content, exact, review, settledWrite, token)).ConfigureAwait(false);
            });
        }

        private sealed partial class ExactFileTarget
        {
            internal async Task<string> PublishOriginalLargeSectionAsync(DeveloperCaptureSource issuer,
                IDeveloperProjectOriginalReadAdmission content, DeveloperExactFileReadBinding exact,
                DeveloperLargeSourceSectionReview review, HomeOriginalLargeSourceWriteEntry write, CancellationToken token)
            {
                const string temporaryPrefix = ".haven-section-recovery-";
                var full = OriginalFullPath;
                var version = OriginalReadVersion;
                using var activeRoot = new OriginalLinuxPathLease(Root.Physical.OriginalProjectRoot);
                var parentPath = Path.GetDirectoryName(full)!;
                using var parent = activeRoot.OpenDirectory(parentPath, flushable: true);
                var parentIdentity = ReadLinuxIdentity(parent);
                var leaf = Path.GetFileName(full);
                var temporary = temporaryPrefix + Guid.NewGuid().ToString("N");
                if ((version.Mode & 0xe00) != 0 || !HasOriginalVersion()) throw new IOException("The exact ordinary source file changed.");
                using var stageHandle = OpenLinuxAt(parent, ".", LinuxAnonymousWrite, 0x180); // private O_TMPFILE, no directory entry
                var created = ReadLinuxIdentity(stageHandle);
                if (!created.IsRegular || created.Links != 0 ||
                    LinuxFchmod(LinuxDescriptor(stageHandle), (uint)(version.Mode & 0x1ff)) != 0)
                    throw new IOException("The private source stage could not preserve ordinary source permissions.");
                using var borrowed = new SafeFileHandle(stageHandle.DangerousGetHandle(), ownsHandle: false);
                using var stage = new FileStream(borrowed, FileAccess.ReadWrite, 65_536, isAsync: false);
                using var before = issuer.Invoke(() => content.RunOriginalRead(
                    () => OpenOriginalLargeSourceStream(issuer, content), token));
                var result = await DeveloperLargeSourceSectionStage.StageAsync(before, stage, review.OriginalBytes,
                    review.Edit.Offset, review.Edit.OriginalSection, review.Edit.ReplacementSection, token).ConfigureAwait(false);
                if (result.OriginalBytes != review.OriginalBytes || result.StagedBytes != review.ReplacementBytes ||
                    result.BeforeSha256 != review.OriginalSha256 || result.AfterSha256 != review.ReplacementSha256)
                    throw new IOException("The original file changed after review; nothing was published.");
                await stage.FlushAsync(token).ConfigureAwait(false);
                stage.Flush(flushToDisk: true);
                var ready = ReadLinuxIdentity(stageHandle);
                if (!ready.IsRegular || ready.Links != 0 || !created.SameFile(ready) || ready.Size != (ulong)review.ReplacementBytes)
                    throw new IOException("The exact anonymous stage changed before publication.");

                var swapped = false;
                var named = false;
                try
                {
                    await write.RunFinalOriginalSwapAsync(exact, review, () =>
                    {
                        DemandParent();
                        token.ThrowIfCancellationRequested();
                        if (!HasOriginalVersion()) throw new IOException("The original source changed before the atomic swap.");
                        using var current = OpenLinuxAt(parent, leaf, LinuxPath | LinuxCloseOnExec);
                        DemandLinuxDescriptorPath(current, full);
                        if (!version.SameReadVersion(ReadLinuxIdentity(current)) ||
                            !ready.SameReadVersion(ReadLinuxIdentity(stageHandle)))
                            throw new IOException("The selected version or stage changed before the atomic swap.");
                        if (LinuxLinkAt(LinuxDescriptor(stageHandle), "", LinuxDescriptor(parent), temporary, 0x1000) != 0)
                            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The approved anonymous stage could not be linked.");
                        named = true;
                        // Exchange retains the previous inode until the replacement and old
                        // identity are durably verified. A sudden pre-swap race cannot destroy
                        // an unrelated original; an uncertain result retains both exact leaves.
                        if (LinuxRenameAt2(LinuxDescriptor(parent), temporary, LinuxDescriptor(parent), leaf, 2U) != 0)
                            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The approved original source exchange did not complete.");
                        swapped = true;
                        DemandExchanged();
                        if (LinuxFsync(LinuxDescriptor(parent)) != 0)
                            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The original source directory could not confirm the exchange.");
                        return true;
                    }, token).ConfigureAwait(false);

                    stage.Position = 0;
                    var verified = Convert.ToHexString(await SHA256.HashDataAsync(stage, CancellationToken.None).ConfigureAwait(false)).ToLowerInvariant();
                    if (stage.Length != review.ReplacementBytes || verified != review.ReplacementSha256)
                        throw new IOException("The published source did not match the reviewed bytes; both original leaves are retained.");
                    DemandExchanged();
                    if (LinuxLargeSourceUnlinkAt(LinuxDescriptor(parent), temporary, 0) != 0 ||
                        LinuxFsync(LinuxDescriptor(parent)) != 0)
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "The verified source exchange could not settle cleanup.");
                    return verified;
                }
                catch
                {
                    // Before the swap this known stage is ours to remove. On any
                    // uncertain swap/verification outcome, preserve both named inodes.
                    if (named && !swapped)
                        try
                        {
                            DemandParent();
                            using var abandoned = OpenLinuxAt(parent, temporary, LinuxPath | LinuxCloseOnExec);
                            if (ReadLinuxIdentity(abandoned).SameFile(ready))
                                _ = LinuxLargeSourceUnlinkAt(LinuxDescriptor(parent), temporary, 0);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { }
                    throw;
                }

                void DemandParent()
                {
                    issuer.DemandCurrent(Root.Physical);
                    activeRoot.DemandCurrent();
                    DemandLinuxDescriptorPath(parent, parentPath);
                    using var currentParent = activeRoot.OpenDirectory(parentPath);
                    if (!ReadLinuxIdentity(currentParent).SameFile(parentIdentity))
                        throw new IOException("The original source parent changed.");
                }

                void DemandExchanged()
                {
                    DemandParent();
                    using var published = OpenLinuxAt(parent, leaf, LinuxPath | LinuxCloseOnExec);
                    using var retained = OpenLinuxAt(parent, temporary, LinuxPath | LinuxCloseOnExec);
                    DemandLinuxDescriptorPath(published, full);
                    var old = ReadLinuxIdentity(retained);
                    var next = ReadLinuxIdentity(published);
                    if (!old.IsRegular || old.Links != 1 || old.Size != version.Size || !old.SameFile(version) ||
                        !next.IsRegular || next.Links != 1 || next.Size != ready.Size || !next.SameFile(ready))
                        throw new IOException("The original source changed at exchange; both leaves are preserved for recovery.");
                }
            }
        }

        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        private static extern int LinuxLargeSourceUnlinkAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string leaf, int flags);
    }
}
