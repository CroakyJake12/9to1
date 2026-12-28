using System.Security.Cryptography;
using System.Text;

namespace HavenOS.Apps.Dev.Autonomous;

public sealed partial record DeveloperWorkforceWorktree
{
    public string Review(Change[] changes) => string.Join("\n\n", changes.Select(change =>
    {
        var part = Parts[change.Edit.File - 1];
        return $"{part.Path} · {part.First}–{part.Last}\n" + Hunk(change.Edit);
    }));

    // Preview only changed lines. The actual patch is read back from Git after writing.
    private static string Hunk(Edit edit)
    {
        var left = edit.Before.Split('\n');
        var right = edit.After.Split('\n');
        int prefix = 0, suffix = 0;
        while (prefix < Math.Min(left.Length, right.Length) && left[prefix] == right[prefix]) prefix++;
        while (prefix + suffix < Math.Min(left.Length, right.Length) && left[^(suffix + 1)] == right[^(suffix + 1)]) suffix++;
        return string.Join("\n", left[prefix..^suffix].Select(line => "- " + line)
            .Concat(right[prefix..^suffix].Select(line => "+ " + line)));
    }

    public async Task ApplyAsync(Change[] reviewed, CancellationToken token)
    {
        await RevalidateAsync([], token);
        var changes = Prepare(reviewed.Select(c => c.Edit).ToArray());
        Require(changes.SequenceEqual(reviewed), "The proposed edits changed. Review the files again.");
        var committed = new Stack<(Part Part, byte[] Original, string Expected)>();
        try
        {
            foreach (var proposal in changes)
            {
                token.ThrowIfCancellationRequested();
                var edit = proposal.Edit;
                var part = Parts[edit.File - 1];
                var current = Read(Root, part.Path);
                Require(current.Digest == part.Hash, "The file changed before the edit.");
                var nl = current.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var lines = current.Text.Split(nl);
                var next = string.Join(nl, lines.Take(part.First - 1)
                    .Concat(edit.After.Split('\n')).Concat(lines.Skip(part.Last)));
                var replacement = Encode(next, current.Bom);
                Require(Convert.ToHexString(SHA256.HashData(replacement)) == proposal.ExpectedHash,
                    "The proposed content does not match the reviewed bytes.");
                Replace(part, replacement, part.Hash);
                committed.Push((part, Encode(current.Text, current.Bom), proposal.ExpectedHash));
            }
            _ = await DiffAsync(changes, token);
        }
        catch (Exception error)
        {
            // Never roll back over someone else's subsequent changes.
            var rollback = new List<Exception>();
            while (committed.TryPop(out var saved))
            {
                try { Replace(saved.Part, saved.Original, saved.Expected); }
                catch (Exception conflict) { rollback.Add(conflict); }
            }
            if (rollback.Count != 0)
                throw new AggregateException("Partial edit. Inspect the linked worktree before proceeding.", [error, .. rollback]);
            throw;
        }
    }

    private void Replace(Part file, byte[] bytes, string expected)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var path = SourcePath(Root, file.Path);
        var mode = File.GetUnixFileMode(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".9to1tmp";
        using var output = new FileStream(temp, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        try
        {
            output.Write(bytes);
            output.Flush(true);
            File.SetUnixFileMode(temp, mode & (UnixFileMode)0x1ff);
            Require(Read(Root, file.Path).Digest == expected, "File changed before publication.");
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
