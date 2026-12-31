using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CakeOS.Cui.Runtime;
using Haven.Application;
using MailLimits = HavenOS.Mail.MailAttachmentLimits;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Mail;

public sealed partial class ConnectPage
{
    private long _selectionId;
    private long _richSession = -1;
    private const string RichStart = "<div data-connect-format=\"1\">";
    private static readonly Regex Inline = new(
        @"\*\*(?<bold>[^*\r\n]+)\*\*|_(?<italic>[^_\r\n]+)_|\+\+(?<underline>[^+\r\n]+)\+\+|~~(?<strike>[^~\r\n]+)~~|" +
        "\x60(?<code>[^\x60\r\n]+)\x60", RegexOptions.NonBacktracking);
    private static readonly (string Group, string Marker, string Tag)[] Formats =
        [("bold", "**", "strong"), ("italic", "_", "em"), ("underline", "++", "u"), ("strike", "~~", "s"), ("code", "\x60", "code")];

    private bool ImportedHtml => _mail.ComposeHtmlBody.Length > 0
        && !_mail.ComposeHtmlBody.StartsWith(RichStart, StringComparison.Ordinal);

    private string BodySource()
    {
        if (!_mail.ComposeHtmlBody.StartsWith(RichStart, StringComparison.Ordinal)
            || !_mail.ComposeHtmlBody.EndsWith("</div>", StringComparison.Ordinal)) return _mail.ComposeBody;
        var source = _mail.ComposeHtmlBody[RichStart.Length..^6].Replace("<br>", "\n");
        foreach (var (_, marker, tag) in Formats)
            source = source.Replace($"<{tag}>", marker).Replace($"</{tag}>", marker);
        return WebUtility.HtmlDecode(source);
    }

    private static CuiFormattedText FormatBody(string text, out string html)
    {
        var runs = new List<CuiFormattedTextRun>();
        var output = new StringBuilder(RichStart);
        var start = 0;
        void Plain(string part)
        {
            if (part.Length == 0) return;
            runs.Add(new(part));
            output.Append(WebUtility.HtmlEncode(part).ReplaceLineEndings("<br>"));
        }
        foreach (Match match in Inline.Matches(text))
        {
            Plain(text[start..match.Index]);
            var format = Formats.First(item => match.Groups[item.Group].Success);
            output.Append('<').Append(format.Tag).Append('>')
                .Append(WebUtility.HtmlEncode(match.Groups[format.Group].Value))
                .Append("</").Append(format.Tag).Append('>');
            runs.Add(new(match.Value, format.Group == "bold" ? FontWeight.Bold : null,
                format.Group == "italic" ? FontStyle.Italic : null,
                Underline: format.Group == "underline", StrikeThrough: format.Group == "strike"));
            start = match.Index + match.Length;
        }
        Plain(text[start..]);
        html = output.Append("</div>").ToString();
        return new CuiFormattedText(text, runs);
    }

    private void SetBody(string source)
    {
        if (ImportedHtml) return;
        if (_richSession != _mail.ComposeGeneration && _mail.ComposeHtmlBody.Length == 0)
        {
            _mail.SetComposeRichBody("", source);
            _data.Set("Formatted", null);
            return;
        }
        _richSession = _mail.ComposeGeneration;
        var formatted = FormatBody(source, out var html);
        _data.Set("Formatted", formatted);
        _mail.SetComposeRichBody(source.Length == 0 ? "" : html, source);
    }

    private void UsePlainText()
    {
        if (!Editing) return;
        _richSession = -1;
        _mail.SetComposeRichBody("", _mail.ComposeBody);
        _data.Set("Formatted", null);
    }

    private void Format(string command)
    {
        if (!Editing || ImportedHtml) return;
        _richSession = _mail.ComposeGeneration;
        var marker = Formats.First(f => f.Group.Equals(command, StringComparison.OrdinalIgnoreCase)).Marker;
        var text = BodySource();
        var prefix = text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ";
        var value = text + prefix + marker + marker;
        SetBody(value);
        _data.Set("Selection", CuiTextSelection.ForText(++_selectionId, value, value.Length - marker.Length, 0));
    }

    private string Signature() => _mail.SelectedAccount is { } account
        ? _signature?.Invoke(account.AccountId) ?? $"{account.DisplayName}\n{account.Address}" : "";

    private void InsertSignature()
    {
        if (Editing && !ImportedHtml) SetBody(BodySource().TrimEnd() + "\n\n" + Signature());
    }

    private IEnumerable<MailAddress> People() => _mail.Messages.SelectMany(item => item.To.Prepend(item.From))
        .Where(item => System.Net.Mail.MailAddress.TryCreate(item.Address, out var address)
            && address.Address == item.Address && !item.Address.Contains(';') && !item.Address.Contains(','))
        .DistinctBy(item => item.Address, StringComparer.OrdinalIgnoreCase)
        .OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase);

    private static IEnumerable<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void AddAddress(string key)
    {
        if (!Editing || !People().Any(person => person.Address == key)) return;
        _mail.ComposeTo = string.Join("; ", Split(_mail.ComposeTo).Append(key).Distinct(StringComparer.OrdinalIgnoreCase));
        _mail.NotifyComposeChanged();
        _showPeople = false;
    }

    private void RemoveAddress(string key)
    {
        if (!Editing || key.Length < 2) return;
        string Omit(string value) => string.Join("; ", Split(value).Where(address => address != key[1..]));
        switch (key[0])
        {
            case 'T': _mail.ComposeTo = Omit(_mail.ComposeTo); break;
            case 'C': _mail.ComposeCc = Omit(_mail.ComposeCc); break;
            case 'B': _mail.ComposeBcc = Omit(_mail.ComposeBcc); break;
        }
        _mail.NotifyComposeChanged();
    }

    private void PublishComposer(bool open)
    {
        _data.Set("Compose", open);
        _data.Set("Editing", Editing);
        _data.Set("Discarding", _discard);
        _data.Set("Reviewing", _mail.IsSendConfirmationOpen && _hold is null);
        _data.Set("Holding", _hold is not null);
        _data.Set("Undo", $"Undo send ({_seconds}s)");
        _data.Set("Locked", _mail.SendUnconfirmed);
        _data.Set("CloseLocked", _mail.SendUnconfirmed && !_mail.IsComposeSending);
        _data.Set("DraftStatus", _mail.ComposeStatus);
        _data.Set("To", _mail.ComposeTo);
        _data.Set("Cc", _mail.ComposeCc);
        _data.Set("Bcc", _mail.ComposeBcc);
        _data.Set("Subject", _mail.ComposeSubject);
        _data.Set("ShowCopies", _copies);
        _data.Set("ToLine", $"To  {_mail.ComposeTo}\nCc  {_mail.ComposeCc}\nBcc  {_mail.ComposeBcc}");
        _data.Set("ShowPeople", _showPeople);
        SetRows("People", _showPeople ? People().Select(person => Item(person.Address, person.Label)).ToArray() : Array.Empty<Row>());
        _data.Set("HasPeople", _mail.Messages.Count > 0 && People().Any());
        _data.Set("Attach", _mail.CanUseAttachments);
        _data.Set("CanSend", _mail.CanSend && !_mail.SendUnconfirmed);
        _data.Set("Imported", ImportedHtml);
        _data.Set("Rich", !ImportedHtml);
        var body = BodySource();
        if (!Equals(_data.Get("Body"), body))
        {
            _data.Set("Body", body);
            _data.Set("Formatted", !ImportedHtml && _mail.ComposeHtmlBody.Length > 0 ? FormatBody(body, out _) : null);
        }
        if (_selectionId == 0) _data.Set("Selection", null);
        _data.Set("AddSignature", !string.IsNullOrWhiteSpace(Signature()));
        SetRows("DraftFiles", _mail.ComposeAttachments.Select((a, i) => Item(i.ToString(),
            $"{a.FileName}  ·  {a.SizeLabel}  ·  Ready")).ToArray());
        IEnumerable<Row> Pills(string field, string text) => Split(text).Distinct()
            .Select(address => Item(field[0] + address, $"{field}  {address}  ×"));
        SetRows("Pills", Pills("To", _mail.ComposeTo).Concat(Pills("Cc", _mail.ComposeCc))
            .Concat(Pills("Bcc", _mail.ComposeBcc)).ToArray());
    }

    private async Task AttachAsync(CancellationToken token)
    {
        if (!Editing || !_mail.CanUseAttachments) return;
        var generation = _mail.ComposeGeneration;
        var storage = Avalonia.Controls.TopLevel.GetTopLevel(View)?.StorageProvider;
        if (storage?.CanOpen != true) { _notice = "File selection is unavailable."; return; }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = "Attach files to email", AllowMultiple = true });
        foreach (var file in files)
        {
            if (!_mail.CanPublishCompose(generation) || !Editing) return;
            if (!MailLimits.IsFileName(file.Name))
            {
                _notice = "Choose a file with a valid name.";
                return;
            }
            var remaining = MailLimits.TotalBytes - _mail.ComposeAttachments.Sum(item => item.Content.LongLength);
            if (remaining <= 0) { _notice = MailLimits.LimitMessage; return; }
            _notice = $"Preparing {file.Name}…";
            Publish();
            try
            {
                await using var stream = await file.OpenReadAsync();
                using var memory = new MemoryStream();
                var buffer = new byte[64 * 1024];
                int count;
                while ((count = await stream.ReadAsync(buffer, token)) != 0)
                {
                    if (memory.Length + count > remaining) { _notice = MailLimits.LimitMessage; return; }
                    memory.Write(buffer, 0, count);
                }
                token.ThrowIfCancellationRequested();
                if (!_mail.CanPublishCompose(generation) || !Editing) return;
                if (memory.Length == 0) { _notice = $"{file.Name} is empty. It was not attached."; return; }
                _mail.AddComposeAttachment(file.Name, MimeKit.MimeTypes.GetMimeType(file.Name), memory.ToArray());
                _notice = "";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { _notice = $"Could not attach {file.Name}. Check the file and try again."; return; }
        }
    }

    private async Task DownloadAsync(MailAttachmentDescriptor attachment, CancellationToken token)
    {
        var account = _mail.SelectedAccount;
        var message = _mail.SelectedMessage;
        bool Current() => !_disposed && account is not null && message is not null &&
            ReferenceEquals(account, _mail.SelectedAccount) && ReferenceEquals(message, _mail.SelectedMessage) &&
            message.Attachments.Any(item => ReferenceEquals(item, attachment));
        if (!Current()) return;
        if (attachment.Size > MailLimits.TotalBytes) { _notice = "Choose an attachment up to 32 MiB."; return; }
        var storage = Avalonia.Controls.TopLevel.GetTopLevel(View)?.StorageProvider;
        if (storage?.CanSave != true) { _notice = "File saving is unavailable."; return; }
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save mail attachment", SuggestedFileName = MailLimits.IsFileName(attachment.FileName)
                ? attachment.FileName : "attachment",
            ShowOverwritePrompt = true
        });
        if (file is null || !Current() || CheckProfile is not null && !await CheckProfile(token)) return;
        using var destination = file.TryGetLocalPath() is { } path
            ? new SelectedLocalOutput(path, replaceConfirmed: true) : null;
        var bytes = await _mail.DownloadAttachmentAsync(attachment, token);
        if (!Current()) return;
        if (bytes.LongLength > MailLimits.TotalBytes || attachment.Size > 0 && bytes.LongLength != attachment.Size)
        {
            _notice = "The attachment size could not be verified. The file was not saved.";
            return;
        }
        token.ThrowIfCancellationRequested();
        if (CheckProfile is not null && !await CheckProfile(token) || !Current()) return;
        await using (var stream = destination?.Open() ?? await file.OpenWriteAsync())
        {
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(bytes, token);
            await stream.FlushAsync(token);
        }
        if (destination is not null)
        {
            if (CheckProfile is not null && !await CheckProfile(token) || !Current()) return;
            destination.Publish(token, bytes.LongLength);
        }
        _notice = $"Saved {file.Name}.";
    }
}
