using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService : IWorkspaceOriginalWriteReviewProvider
{
    public bool SupportsOriginalWriteReview(string toolName) =>
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) &&
        toolName is "write_file" or "replace_in_file" or "apply_change_set";

    private sealed partial class Invocation : IWorkspaceOriginalWriteReviewSource
    {
        private Task<WorkspaceOriginalWriteReviewCapture>? _writeReviewCaptureTask;
        private WorkspaceOriginalWriteReviewCapture? _writeReviewCapture;
        private static readonly UTF8Encoding ReviewUtf8 = new(false, true);

        public Task<WorkspaceOriginalWriteReviewCapture> CaptureOriginalWriteReviewAsync(CancellationToken token)
        {
            DemandIssued();
            if (!Owner.SupportsOriginalWriteReview(_call.Name))
                throw new InvalidOperationException("This original invocation has no native file-change review.");
            lock (_gate)
            {
                if (_sealed) throw new ObjectDisposedException(nameof(Invocation));
                return _writeReviewCaptureTask ??= CaptureReviewPublishedAsync(token);
            }
        }

        private async Task<WorkspaceOriginalWriteReviewCapture> CaptureReviewPublishedAsync(CancellationToken token)
        {
            await Task.Yield();
            return await Own(async actualToken =>
            {
                var readFence = Fence as IWorkspaceOriginalReadFence
                    ?? throw new UnauthorizedAccessException("The original review requires its actual registered action read fence.");
                await using var pin = await Fence.AcquireOriginalCommitPinAsync(actualToken).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("The original file-review retirement pin is unavailable.");
                await readFence.RevalidateOriginalReadAsync(actualToken).ConfigureAwait(false);
                var files = new List<WorkspaceOriginalWriteFileReview>();
                foreach (var (path, declared) in _declaredWrites.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    actualToken.ThrowIfCancellationRequested();
                    var before = await ReadReviewPreimageAsync(path, actualToken).ConfigureAwait(false);
                    if (_call.Name == "replace_in_file" && !before.Existed)
                        throw new FileNotFoundException("The original replacement target does not exist.", path);
                    if (_expectedPreimageHashes.TryGetValue(path, out var expected) &&
                        !string.Equals(expected, WorkspaceToolOriginalDigest.Text(before.Text), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The original change-set expected source does not match the reviewed file.");
                    var after = _call.Name == "replace_in_file" ? ReplacementForOriginal(before.Text) : declared;
                    var encoded = ReviewUtf8.GetBytes(after);
                    files.Add(new(Path.GetRelativePath(Root, path), before.Existed, before.Sha256,
                        before.Bytes, before.Text, before.HasBom, Convert.ToHexString(SHA256.HashData(encoded)), encoded.LongLength, after));
                    lock (_gate)
                    {
                        if (_readPreimages.TryGetValue(path, out var old) && old != before.Text)
                            throw new IOException("The retained source changed during file review capture.");
                        if (before.Existed) _readPreimages[path] = before.Text;
                    }
                }
                // The source manifest binds exact paths, existence, byte hashes, encoding
                // and replacement bytes; display prose alone cannot issue this capture.
                var frozen = Array.AsReadOnly(files.ToArray());
                var manifest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(frozen.Select(file => new
                {
                    file.RelativePath, file.Existed, file.BeforeSha256, file.BeforeBytes,
                    file.BeforeHasUtf8Bom, file.AfterSha256, file.AfterBytes
                }).ToArray())));
                await readFence.RevalidateOriginalReadAsync(actualToken).ConfigureAwait(false);
                var capture = new WorkspaceOriginalWriteReviewCapture(frozen, manifest);
                lock (_gate)
                {
                    if (_sealed) throw new ObjectDisposedException(nameof(Invocation));
                    return _writeReviewCapture = capture;
                }
            }, token).ConfigureAwait(false);
        }

        public bool IsIssuedOriginalWriteReview(WorkspaceOriginalWriteReviewCapture capture)
        { lock (_gate) return ReferenceEquals(capture, _writeReviewCapture); }

        public Task RevalidateOriginalWriteReviewAsync(WorkspaceOriginalWriteReviewCapture capture, CancellationToken token)
        {
            if (!IsIssuedOriginalWriteReview(capture))
                throw new UnauthorizedAccessException("This invocation did not issue the exact source capture.");
            return Own(async actualToken =>
            {
                var readFence = Fence as IWorkspaceOriginalReadFence
                    ?? throw new UnauthorizedAccessException("The original action read fence is unavailable.");
                await using var pin = await Fence.AcquireOriginalCommitPinAsync(actualToken).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("The original review retirement pin is unavailable.");
                await readFence.RevalidateOriginalReadAsync(actualToken).ConfigureAwait(false);
                foreach (var file in capture.Files)
                    await DemandReviewedPreimageAsync(ResolveDeclared(file.RelativePath), file, actualToken).ConfigureAwait(false);
                await readFence.RevalidateOriginalReadAsync(actualToken).ConfigureAwait(false);
                return true;
            }, token);
        }

        private async Task DemandReviewedWriteAsync(string path, string? content, CancellationToken token)
        {
            WorkspaceOriginalWriteReviewCapture? capture;
            lock (_gate) capture = _writeReviewCapture;
            if (capture is null) return; // Existing manual/non-review owners retain their own source contracts.
            var file = capture.Files.SingleOrDefault(value => string.Equals(ResolveDeclared(value.RelativePath), path, PathComparison))
                ?? throw new UnauthorizedAccessException("The exact reviewed manifest does not contain this target.");
            if (content is not null && (!string.Equals(content, file.AfterText, StringComparison.Ordinal) ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(ReviewUtf8.GetBytes(content))), file.AfterSha256, StringComparison.Ordinal)))
                throw new UnauthorizedAccessException("The actual replacement differs from the reviewed bytes.");
            await DemandReviewedPreimageAsync(path, file, token).ConfigureAwait(false);
        }

        public bool ReviewRequiresAbsentTarget(string path)
        {
            lock (_gate) return _writeReviewCapture?.Files.Any(file => !file.Existed &&
                string.Equals(ResolveDeclared(file.RelativePath), path, PathComparison)) == true;
        }

        private async Task DemandReviewedPreimageAsync(string path, WorkspaceOriginalWriteFileReview file, CancellationToken token)
        {
            var current = await ReadReviewPreimageAsync(path, token).ConfigureAwait(false);
            if (current.Existed != file.Existed || current.Bytes != file.BeforeBytes || current.HasBom != file.BeforeHasUtf8Bom ||
                !string.Equals(current.Sha256, file.BeforeSha256, StringComparison.Ordinal) ||
                !string.Equals(current.Text, file.BeforeText, StringComparison.Ordinal))
                throw new IOException("The reviewed file bytes or existence changed; this original write cannot proceed.");
        }

        private string ReplacementForOriginal(string before)
        {
            var oldText = RequiredText("old_text");
            var index = before.IndexOf(oldText, StringComparison.Ordinal);
            if (index < 0) throw new InvalidOperationException("The original old_text was not present.");
            var newText = Text("new_text");
            return Boolean("replace_all") ? before.Replace(oldText, newText, StringComparison.Ordinal)
                : string.Concat(before.AsSpan(0, index), newText, before.AsSpan(index + oldText.Length));
        }

        private sealed record ReviewPreimage(bool Existed, string? Sha256, long Bytes, string Text, bool HasBom);
        private async Task<ReviewPreimage> ReadReviewPreimageAsync(string path, CancellationToken token)
        {
            DemandIssued(); RequireDirectOriginalPath(path); token.ThrowIfCancellationRequested();
            // A reviewed absent file may be created only in an existing direct parent.
            if (_linuxRoot is not null) _linuxRoot.EnsureDirectory(Path.GetDirectoryName(path)!);
            else if (_physicalRoot is not null) _physicalRoot.EnsureDirectory(Path.GetDirectoryName(path)!, null);
            else throw new PlatformNotSupportedException("The native review has no retained physical path owner.");
            SafeFileHandle? handle = null; FileStream? stream = null; Task? actualRead = null;
            var errors = new List<Exception>(); ReviewPreimage? result = null;
            try
            {
                try { handle = _linuxRoot is not null ? _linuxRoot.OpenRead(path) : _physicalRoot!.OpenOriginalRead(path); }
                catch (FileNotFoundException) { return new(false, null, 0, string.Empty, false); }
                LinuxIdentity? before = _linuxRoot is not null ? ReadLinuxIdentity(handle) : null;
                stream = new FileStream(handle, FileAccess.Read, 4096, isAsync: _linuxRoot is null);
                if (stream.Length > 4L * 1024 * 1024)
                    throw new InvalidOperationException("The original file exceeds the existing workspace 4 MB text-read limit.");
                var bytes = new byte[checked((int)stream.Length)];
                actualRead = stream.ReadExactlyAsync(bytes, token).AsTask(); await actualRead.ConfigureAwait(false);
                var extra = new byte[1]; var tail = stream.ReadAsync(extra, token).AsTask(); actualRead = tail;
                if (await tail.ConfigureAwait(false) != 0) throw new IOException("The original source grew during review capture.");
                if (_linuxRoot is not null && before is { } identity)
                {
                    _linuxRoot.DemandCurrent(); DemandLinuxDescriptorPath(handle, path);
                    var after = ReadLinuxIdentity(handle);
                    if (!after.IsRegular || after.Links != 1 || !identity.SameReadVersion(after))
                        throw new IOException("The original source identity changed during review capture.");
                }
                DemandIssued();
                var bom = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf;
                var text = ReviewUtf8.GetString(bytes.AsSpan(bom ? 3 : 0));
                result = new(true, Convert.ToHexString(SHA256.HashData(bytes)), bytes.LongLength, text, bom);
            }
            catch (Exception error) { AddOriginalErrors(errors, actualRead, error); }
            finally
            {
                Task? actualClose = null;
                try { if (stream is not null) { actualClose = stream.DisposeAsync().AsTask(); await actualClose.ConfigureAwait(false); } }
                catch (Exception error) { AddOriginalErrors(errors, actualClose, error); }
                try { handle?.Dispose(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            }
            ThrowOriginalErrors(errors, actualRead?.IsCanceled == true);
            return result ?? throw new InvalidDataException("The original source review produced no byte observation.");
        }
    }
}
