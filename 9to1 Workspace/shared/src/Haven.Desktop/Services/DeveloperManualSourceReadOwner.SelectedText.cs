using System.Text;
using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

public sealed partial class DeveloperManualSourceReadOwner
{
    internal bool CanEditLargeSourceSections => largeTextWrites is not null && capture is IOriginalLargeSourceSectionPublisher;

    internal async Task<LargeSectionSaveResult> SaveOriginalLargeSourceSectionAsync(OriginalSelectedText selected, SelectedTextPage exactPage,
        string edited, Func<string, CancellationToken, Task> presentReview, CancellationToken token)
    {
        if (!CanEditLargeSourceSections || largeTextWrites is not { } owner)
            throw new InvalidOperationException("This source section cannot be saved in the current editor.");
        try
        {
            return await selected.SaveReviewedSectionAsync(exactPage, edited, owner, presentReview, token)
                .ConfigureAwait(false) is null ? LargeSectionSaveResult.Declined : LargeSectionSaveResult.Saved;
        }
        catch (DeveloperOriginalLargeSourceChangedException) { return LargeSectionSaveResult.Stale; }
    }

    internal enum LargeSectionSaveResult { Saved, Declined, Stale }

    internal sealed record SelectedTextPage(string Text, long FirstByte, long NextByte, long TotalBytes);

    /// <summary>The ordinary editor keeps using complete strings for its draft primitives.
    /// Larger sources are read in bounded UTF-8 windows without materializing a draft.</summary>
    internal sealed class OriginalSelectedText(OriginalDirectoryExplorer metadata,
        IFilesOriginalRegisteredSelectedFileRead source, DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission content) : IAsyncDisposable
    {
        private const int ChunkBytes = 65_536;
        private const int LineBoundaryWindow = 1024;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly object _closeGate = new();
        private Task? _close;
        private bool _folderTransferred;
        // After the document has been read, transfer its existing folder lease once.
        // Build owns retirement of the live Explorer. The content claim still ends here.
        internal Task<bool> PrepareExplorerAsync(CancellationToken token) => metadata.Navigation.RootAsync(token);
        internal OriginalDirectoryExplorer TransferExplorer()
        {
            lock (_closeGate)
            {
                if (_folderTransferred || _close != null) throw new InvalidOperationException("This folder read has ended.");
                _folderTransferred = true;
                return metadata;
            }
        }

        internal string RelativePath => binding.Target.RelativePath;
        internal long SizeBytes => binding.Target.ObservedSizeBytes;
        internal bool RequiresPagedViewer => SizeBytes > DeveloperProjectSetupIntent.MaximumFileBytes;

        internal async Task<string> ReadCompleteEditorTextAsync(CancellationToken token)
        {
            if (RequiresPagedViewer) throw new InvalidOperationException("Use the large-file text viewer.");
            var output = new StringBuilder();
            var offset = 0L;
            do
            {
                var page = await OpenNextPageAsync(offset, token).ConfigureAwait(false);
                output.Append(page.Text);
                offset = page.NextByte;
            } while (offset < SizeBytes);
            return output.ToString();
        }

        internal async Task<SelectedTextPage> OpenNextPageAsync(long offset, CancellationToken token)
        {
            var bytes = await source.ReadFileChunkAsync(binding, content, offset, ChunkBytes, token).ConfigureAwait(false);
            var count = bytes.Length;
            if (offset + count < SizeBytes)
            {
                // A chunk can end in the middle of a UTF-8 scalar. Re-read that
                // trailing incomplete scalar as the first bytes of the next page.
                var lead = count - 1;
                while (lead >= 0 && Continuation(bytes[lead])) lead--;
                if (lead < 0) throw new InvalidDataException("The selected file is not UTF-8 text.");
                var width = bytes[lead] switch { >= 0xC2 and <= 0xDF => 2, >= 0xE0 and <= 0xEF => 3, >= 0xF0 and <= 0xF4 => 4, _ => 1 };
                if (count - lead < width) count = lead;
                // Prefer finishing the visible section on a real line break,
                // without retaining a huge line or changing a byte of the source.
                var start = Math.Max(0, count - LineBoundaryWindow);
                var newline = bytes.AsSpan(start, count - start).LastIndexOf((byte)'\n');
                if (newline >= 0) count = start + newline + 1;
            }
            return new(Decode(bytes, 0, count), offset, offset + count, SizeBytes);
        }

        internal async Task<SelectedTextPage> OpenPreviousPageAsync(long end, CancellationToken token)
        {
            if (end <= 0 || end > SizeBytes) throw new ArgumentOutOfRangeException(nameof(end));
            var count = (int)Math.Min(end, ChunkBytes);
            var offset = end - count;
            var bytes = await source.ReadFileChunkAsync(binding, content, offset, count, token).ConfigureAwait(false);
            var start = 0;
            if (offset > 0)
                while (start < bytes.Length && Continuation(bytes[start])) start++;
            if (start > 3) throw new InvalidDataException("The selected file is not UTF-8 text.");
            if (offset > 0 && bytes.Length - start > LineBoundaryWindow)
            {
                var line = bytes.AsSpan(start, LineBoundaryWindow).IndexOf((byte)'\n');
                if (line >= 0) start += line + 1;
            }
            return new(Decode(bytes, start, bytes.Length - start), offset + start, end, SizeBytes);
        }

        internal async Task<string?> SaveReviewedSectionAsync(SelectedTextPage exactPage, string edited,
            HomeDeveloperLargeSourceWriteReview writes, Func<string, CancellationToken, Task> presentReview, CancellationToken token)
        {
            if (!RequiresPagedViewer || exactPage.TotalBytes != SizeBytes || exactPage.FirstByte < 0 ||
                exactPage.NextByte <= exactPage.FirstByte || exactPage.NextByte > SizeBytes ||
                StrictUtf8.GetByteCount(exactPage.Text) != exactPage.NextByte - exactPage.FirstByte)
                throw new IOException("The selected source section must be reopened before editing.");
            string normalized = NormalizeEditedSection(exactPage.FirstByte, exactPage.Text, edited);
            if (string.Equals(exactPage.Text, normalized, StringComparison.Ordinal))
                throw new InvalidOperationException("Make a change to this section before saving.");
            var edit = new DeveloperLargeSourceSectionEdit(exactPage.FirstByte, exactPage.Text, normalized);
            await writes.DemandCurrentFileVersionAsync(binding, token).ConfigureAwait(false);
            var review = await source.PrepareLargeSectionReviewAsync(binding, content, edit, token).ConfigureAwait(false);
            return await writes.ReviewAndApplyAsync(binding, content, review, presentReview, token).ConfigureAwait(false);
        }

        internal static string NormalizeEditedSection(long offset, string exact, string edited)
        {
            if (offset == 0)
            {
                var withBom = exact.StartsWith('\uFEFF');
                edited = edited.TrimStart('\uFEFF');
                if (withBom) edited = "\uFEFF" + edited;
            }
            var breaks = NewlineKinds(exact);
            var proposed = NewlineKinds(edited);
            if (breaks.Count == 1)
            {
                // The multiline editor may present CRLF and CR as LF. Preserve
                // the selected text's unambiguous original file convention.
                var logical = edited.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
                return breaks.Single() == "\n" ? logical : logical.Replace("\n", breaks.Single(), StringComparison.Ordinal);
            }
            if (breaks.Count > 1 && !breaks.SetEquals(proposed))
                throw new InvalidDataException("This section uses mixed line endings. Keep those line endings to save without changing its format.");
            return edited;

            static HashSet<string> NewlineKinds(string value)
            {
                var kinds = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < value.Length; i++)
                    if (value[i] == '\n') kinds.Add("\n");
                    else if (value[i] == '\r')
                    {
                        if (i + 1 < value.Length && value[i + 1] == '\n') { kinds.Add("\r\n"); i++; }
                        else kinds.Add("\r");
                    }
                return kinds;
            }
        }

        private static bool Continuation(byte value) => (value & 0xc0) == 0x80;
        private static string Decode(byte[] bytes, int start, int count)
        {
            if (bytes.AsSpan(start, count).Contains((byte)0))
                throw new InvalidDataException("The selected file is binary, not text.");
            try { return StrictUtf8.GetString(bytes, start, count); }
            catch (DecoderFallbackException error)
            { throw new InvalidDataException("The selected file is not UTF-8 text.", error); }
        }

        public ValueTask DisposeAsync()
        {
            lock (_closeGate) return new(_close ??= CloseAsync());
        }

        private async Task CloseAsync()
        {
            try { await content.DisposeAsync().ConfigureAwait(false); }
            catch (Exception contentError)
            {
                if (_folderTransferred) throw;
                try { await metadata.DisposeAsync().ConfigureAwait(false); }
                catch (Exception metadataError)
                { throw new AggregateException("Selected file content and source did not close cleanly.", contentError, metadataError); }
                throw;
            }
            if (!_folderTransferred) await metadata.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task<OriginalSelectedText?> OpenOriginalSelectedTextAsync(DeveloperResolvedProject project, string path,
        Func<string, CancellationToken, Task> presentReview, CancellationToken token)
    {
        DemandSafeProjectRelativePath(path);
        if (reads is not HomeDeveloperProjectReadAdmissionSource home)
            throw new InvalidOperationException("The canonical Home source review is unavailable.");
        var metadata = await OpenOriginalDirectoryExplorerAsync(project, true, presentReview, token).ConfigureAwait(false);
        if (metadata == null) return null;
        try
        {
            if (metadata.OriginalMetadata is not IFilesOriginalRegisteredSelectedFileRead source)
                throw new NotSupportedException("The native provider cannot read selected file chunks.");
            var binding = await source.PrepareFileAsync(path, token).ConfigureAwait(false);
            var content = await home.TryAcquireSelectedFileAsync(binding, token, presentReview).ConfigureAwait(false);
            if (content != null) return new(metadata, source, binding, content);
        }
        catch (Exception error)
        {
            try { await metadata.DisposeAsync().ConfigureAwait(false); }
            catch (Exception closeError)
            { throw new AggregateException("Selected file acquisition and source close failed.", error, closeError); }
            throw;
        }
        await metadata.DisposeAsync().ConfigureAwait(false);
        return null;
    }
}
