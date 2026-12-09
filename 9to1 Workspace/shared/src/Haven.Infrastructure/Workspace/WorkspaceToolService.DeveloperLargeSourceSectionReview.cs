using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IDeveloperLargeSourceSectionReviewSource
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<DeveloperLargeSourceSectionReview, ExactSectionReview> _largeReviews = new();
        private sealed record ExactSectionReview(DeveloperExactFileReadBinding Exact,
            IDeveloperProjectOriginalReadAdmission Content, ExactFileTarget Target);

        public bool IsIssuedOriginalLargeSourceReview(DeveloperExactFileReadBinding original,
            IDeveloperProjectOriginalReadAdmission read, DeveloperLargeSourceSectionReview review) =>
            _largeReviews.TryGetValue(review, out var actual) && ReferenceEquals(actual.Exact, original) &&
            ReferenceEquals(actual.Content, read) &&
            IsIssuedOriginalExactFileReadTarget(original.Root, original.Selection, original.MetadataRead, actual.Target);

        public Task<DeveloperLargeSourceSectionReview> PrepareOriginalLargeSourceReviewAsync(DeveloperExactFileReadBinding exact,
            IDeveloperProjectOriginalReadAdmission content, DeveloperLargeSourceSectionEdit edit, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(edit);
            if (ReferenceEquals(exact.MetadataRead, content) || exact.Target is not ExactFileTarget target ||
                !IsIssuedOriginalExactFileReadTarget(exact.Root, exact.Selection, exact.MetadataRead, target) ||
                admissions is not IDeveloperExactFileContentAdmissionSource claims)
                throw new UnauthorizedAccessException("The same original selected-file and separate content READ are required.");
            var physical = target.Root.Physical;
            return Start(physical, async () =>
            {
                await CheckRootReadAsync(physical, exact.Selection, exact.MetadataRead, token).ConfigureAwait(false);
                await Observe(physical, () => claims.ValidateExactFileContentAdmissionAsync(exact, content, token)).ConfigureAwait(false);
                using var stream = Invoke(() => content.RunOriginalRead(() => target.OpenOriginalLargeSourceStream(this, content), token));
                var preview = await DeveloperLargeSourceSectionStage.PreviewAsync(stream, target.ObservedSizeBytes, edit.Offset,
                    edit.OriginalSection, edit.ReplacementSection, token).ConfigureAwait(false);
                await Observe(physical, () => claims.ValidateExactFileContentAdmissionAsync(exact, content, token)).ConfigureAwait(false);
                await CheckRootReadAsync(physical, exact.Selection, exact.MetadataRead, token).ConfigureAwait(false);
                if (!Invoke(() => content.RunOriginalRead(target.HasOriginalVersion, token)))
                    throw new IOException("The selected source changed while the edit was prepared.");
                var result = new DeveloperLargeSourceSectionReview(preview.OriginalBytes, preview.StagedBytes, preview.BeforeSha256,
                    preview.AfterSha256, edit);
                _largeReviews.Add(result, new(exact, content, target));
                return result;
            });
        }

        // Apply will reuse this very same selected-file/native content witness.
        // The stream never exposes its descriptor or bytes outside the fixed-buffer
        // transform and asks the retained content claim before every read.
        private sealed class ExactLargeContentStream(DeveloperCaptureSource owner, ExactFileTarget target,
            IDeveloperProjectOriginalReadAdmission read, SafeFileHandle opened) : Stream
        {
            private long _position;
            public override bool CanRead => !opened.IsClosed;
            public override bool CanSeek => !opened.IsClosed;
            public override bool CanWrite => false;
            public override long Length => target.ObservedSizeBytes;
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).GetAwaiter().GetResult();
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (buffer.Length > 65_536) throw new ArgumentOutOfRangeException(nameof(buffer));
                var count = owner.Invoke(() => read.RunOriginalRead(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (opened.IsClosed || !target.HasOriginalVersion())
                        throw new IOException("The original selected file changed during review.");
                    return RandomAccess.Read(opened, buffer.Span, _position);
                }, cancellationToken));
                _position = checked(_position + count);
                return ValueTask.FromResult(count);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) opened.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
