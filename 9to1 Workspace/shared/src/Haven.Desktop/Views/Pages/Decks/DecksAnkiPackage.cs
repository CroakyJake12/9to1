using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HavenOS.Apps.Cards;
using Microsoft.Data.Sqlite;

namespace Haven.Desktop.Views.Pages.Decks;

/// <summary>Legacy collection.anki2 interchange, two text fields only. No template,
/// media path, extension, script or personal study state is executed or imported.</summary>
internal static class DecksAnkiPackage
{
    private const int Limit = 32 * 1024 * 1024;
    private const int MaxNotes = 20000;

    public static async Task<string> ReadAsync(Stream input, CancellationToken token)
    {
        using var bytes = new MemoryStream();
        await CopyBoundedAsync(input, bytes, token);
        bytes.Position = 0;
        return await Task.Run(async () =>
        {
            using var package = new ZipArchive(bytes, ZipArchiveMode.Read, true);
            if (package.Entries.Count > 2 || package.Entries.Any(entry =>
                entry.FullName is not ("collection.anki2" or "media"))) throw new InvalidDataException();
            if (package.GetEntry("media") is { } map)
            {
                if (map.Length > 1024) throw new InvalidDataException();
                using var manifest = map.Open();
                using var parsed = JsonDocument.Parse(manifest);
                if (parsed.RootElement.ValueKind != JsonValueKind.Object || parsed.RootElement.EnumerateObject().Any())
                    throw new InvalidDataException();
            }
            var collection = package.Entries.Single(entry => entry.FullName == "collection.anki2");
            if (collection.Length is <= 0 or > Limit) throw new InvalidDataException();
            using var scratch = new Scratch();
            await using (var source = collection.Open())
            await using (var file = new FileStream(scratch.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await CopyBoundedAsync(source, file, token);
            using var connection = scratch.Open(readOnly: true);
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT type FROM pragma_table_list WHERE schema='main' AND name='notes'";
            if (command.ExecuteScalar() is not "table") throw new InvalidDataException();
            command.CommandText = "SELECT hidden FROM pragma_table_xinfo('notes') WHERE name='flds'";
            if (command.ExecuteScalar() is not 0L) throw new InvalidDataException();
            command.CommandText = "SELECT flds FROM main.notes LIMIT 20001";
            using var reader = command.ExecuteReader();
            var draft = new StringBuilder("Front\tBack\n");
            int count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxNotes) throw new InvalidDataException();
                var fields = reader.GetString(0).Split('\u001f');
                if (fields.Length != 2 || fields.Any(value => value.Length > 65536)) throw new InvalidDataException();
                draft.Append(Plain(fields[0])).Append('\t').Append(Plain(fields[1])).Append('\n');
                if (draft.Length > Limit / 2) throw new InvalidDataException();
            }
            return count == 0 ? throw new InvalidDataException() : draft.ToString();
        }, token);
    }

    private static string Plain(string field)
    {
        var breaks = Regex.Replace(field, @"(?i)<br\s*/?>", "\n", RegexOptions.NonBacktracking);
        if (Regex.IsMatch(breaks, @"(?i)<[^>]*>|\[sound:", RegexOptions.NonBacktracking))
            throw new InvalidDataException();
        var text = WebUtility.HtmlDecode(breaks);
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, CancellationToken token)
    {
        var buffer = new byte[65536];
        int read, remaining = Limit;
        while ((read = await source.ReadAsync(buffer, token)) > 0)
        {
            if (read > remaining) throw new InvalidDataException();
            remaining -= read;
            await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    public static Task<byte[]> WriteAsync(CardSet set, CancellationToken token) => Task.Run(() =>
    {
        var cards = set.Cards.Where(card => !card.IsDeleted).Take(MaxNotes + 1).ToArray();
        if (cards.Length is 0 or > MaxNotes || cards.Sum(card => (long)card.Front.SearchText.Length +
            card.Back.SearchText.Length) > Limit / 4) throw new InvalidDataException();
        using var scratch = new Scratch();
        using (var connection = scratch.Open(readOnly: false))
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE col(id INTEGER PRIMARY KEY,crt INTEGER,mod INTEGER,scm INTEGER,ver INTEGER,dty INTEGER,usn INTEGER,ls INTEGER,conf TEXT,models TEXT,decks TEXT,dconf TEXT,tags TEXT);
                CREATE TABLE notes(id INTEGER PRIMARY KEY,guid TEXT,mid INTEGER,mod INTEGER,usn INTEGER,tags TEXT,flds TEXT,sfld INTEGER,csum INTEGER,flags INTEGER,data TEXT);
                CREATE TABLE cards(id INTEGER PRIMARY KEY,nid INTEGER,did INTEGER,ord INTEGER,mod INTEGER,usn INTEGER,type INTEGER,queue INTEGER,due INTEGER,ivl INTEGER,factor INTEGER,reps INTEGER,lapses INTEGER,left INTEGER,odue INTEGER,odid INTEGER,flags INTEGER,data TEXT);
                CREATE TABLE revlog(id INTEGER PRIMARY KEY,cid INTEGER,usn INTEGER,ease INTEGER,ivl INTEGER,lastIvl INTEGER,factor INTEGER,time INTEGER,type INTEGER);
                CREATE TABLE graves(usn INTEGER,oid INTEGER,type INTEGER);
                INSERT INTO col VALUES(1,$now,$ms,$ms,11,0,0,0,'{}',$models,$decks,'{}','{}');
                """;
            var instant = DateTimeOffset.UtcNow;
            var ms = instant.ToUnixTimeMilliseconds();
            var model = new
            {
                id = ms, name = "Decks Basic", type = 0, mod = ms / 1000, usn = -1, sortf = 0, did = ms,
                flds = new[] { "Front", "Back" }.Select((name, ord) => new
                    { name, ord, sticky = false, rtl = false, font = "Arial", size = 20, media = Array.Empty<string>() }),
                tmpls = new[] { new { name = "Card", ord = 0, qfmt = "{{Front}}", afmt = "{{FrontSide}}<hr id=answer>{{Back}}",
                    bqfmt = "", bafmt = "", did = (long?)null } },
                css = ".card { text-align: center; }", latexPre = "", latexPost = "",
                req = new object[] { new object[] { 0, "all", new[] { 0 } } }, tags = Array.Empty<string>()
            };
            var deck = new { id = ms, name = set.Title, mod = ms / 1000, usn = -1, desc = "", dyn = 0, collapsed = false,
                conf = 1, extendNew = 0, extendRev = 0, newToday = new[] { 0, 0 }, revToday = new[] { 0, 0 },
                lrnToday = new[] { 0, 0 }, timeToday = new[] { 0, 0 } };
            command.Parameters.AddWithValue("$now", ms / 1000);
            command.Parameters.AddWithValue("$ms", ms);
            command.Parameters.AddWithValue("$models", JsonSerializer.Serialize(new Dictionary<long, object> { [ms] = model }));
            command.Parameters.AddWithValue("$decks", JsonSerializer.Serialize(new Dictionary<long, object> { [ms] = deck }));
            command.ExecuteNonQuery();
            command.Parameters.RemoveAt("$models");
            command.Parameters.RemoveAt("$decks");
            command.CommandText = """
                INSERT INTO notes VALUES($id,$guid,$ms,$now,-1,'',$fields,$front,$sum,0,'');
                INSERT INTO cards VALUES($id,$id,$ms,0,$now,-1,0,0,$due,0,0,0,0,0,0,0,0,'');
                """;
            static string Html(string text) => WebUtility.HtmlEncode(text.Replace("\u001f", " ")).ReplaceLineEndings("<br>");
            var due = 0;
            foreach (var card in cards)
            {
                token.ThrowIfCancellationRequested();
                var front = card.Front.SearchText;
                if (string.IsNullOrWhiteSpace(front) || string.IsNullOrWhiteSpace(card.Back.SearchText))
                    throw new InvalidDataException();
                // The legacy format specifies a four-byte SHA-1 prefix for duplicate detection.
                var sum = BinaryPrimitives.ReadUInt32BigEndian(SHA1.HashData(Encoding.UTF8.GetBytes(front)));
                command.Parameters.AddWithValue("$id", ms + due);
                command.Parameters.AddWithValue("$guid", card.CardId.ToString("N"));
                command.Parameters.AddWithValue("$fields", Html(front) + "\u001f" + Html(card.Back.SearchText));
                command.Parameters.AddWithValue("$front", front);
                command.Parameters.AddWithValue("$sum", (long)sum);
                command.Parameters.AddWithValue("$due", ++due);
                command.ExecuteNonQuery();
                while (command.Parameters.Count > 2) command.Parameters.RemoveAt(command.Parameters.Count - 1);
            }
            transaction.Commit();
        }
        token.ThrowIfCancellationRequested();
        if (new FileInfo(scratch.Path).Length > Limit) throw new InvalidDataException();
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            archive.CreateEntryFromFile(scratch.Path, "collection.anki2");
            using var media = archive.CreateEntry("media").Open();
            media.Write("{}"u8);
        }
        return output.ToArray();
    }, token);

    private sealed class Scratch : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("9to1-decks-");
        public string Path => System.IO.Path.Combine(_folder.FullName, "collection.anki2");
        public SqliteConnection Open(bool readOnly)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
                Pooling = false, Cache = SqliteCacheMode.Private
            }.ToString());
            try { connection.Open(); return connection; }
            catch { connection.Dispose(); throw; }
        }

        public void Dispose()
        {
            File.Delete(Path);
            File.Delete(Path + "-journal");
            File.Delete(Path + "-wal");
            File.Delete(Path + "-shm");
            _folder.Delete();
        }
    }
}
