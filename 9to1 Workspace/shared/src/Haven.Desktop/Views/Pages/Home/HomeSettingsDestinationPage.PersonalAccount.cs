using System.Buffers.Binary;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private readonly TextBox _cloudEmail = new() { IsUndoEnabled = false, MaxLength = 254 };
    private readonly TextBox _cloudName = new() { IsUndoEnabled = false, MaxLength = 64 };
    private readonly TextBox _cloudPassword = SecretField(256);
    private readonly TextBox _cloudCode = SecretField(6);
    private readonly TextBox _cloudEnrol = SecretField(6);
    private readonly Image _cloudQr = new();
    private Bitmap? _qrBitmap;
    private PersonalInvitation? _invitation;
    private PersonalSession? _cloudSession;
    private readonly PersonalCloudClient _cloud = new();
    private readonly List<CloudRow> _cloudRows = [];
    private string _cloudSection = "Files";
    private string _cloudStatus = "";
    private bool _useMail, _confirmMail, _cloudBusy;
    private long _personalEpoch;
    private IDisposable? _sessionClock;
    private CancellationTokenSource? _personalStop;
    private sealed record CloudRow(string Key, string Title, string Detail, string Action,
        PersonalFile? File = null, PersonalDevice? Device = null);
    private bool PersonalPage => (_category is "account-profile" or "account-storage") &&
        (_cloudSession != null || PersonalCloudClient.Enabled);

    private static TextBox SecretField(int maxLength) => new()
    {
        IsUndoEnabled = false, PasswordChar = '●', RevealPassword = false, MaxLength = maxLength
    };

    private void MountPersonalFields()
    {
        _loader.BindAuthoredControl("personal-email", _ => _cloudEmail);
        _loader.BindAuthoredControl("personal-name", _ => _cloudName);
        _loader.BindAuthoredControl("personal-password", _ => _cloudPassword);
        _loader.BindAuthoredControl("personal-code", _ => _cloudCode);
        _loader.BindAuthoredControl("personal-enrol-code", _ => _cloudEnrol);
        _loader.BindAuthoredControl("personal-code-image", _ => _cloudQr);
    }

    private void ForgetInvitation()
    {
        _cloudName.Text = "";
        _cloudQr.Source = null;
        _qrBitmap?.Dispose();
        _qrBitmap = null;
        if (_invitation != null) CryptographicOperations.ZeroMemory(_invitation.QrPng);
        _invitation = null;
    }

    private void ClearCloudInput()
    {
        _cloudEmail.Text = _cloudPassword.Text = _cloudCode.Text = _cloudEnrol.Text = "";
        _useMail = _confirmMail = false;
        ForgetInvitation();
    }

    private void LeavePersonalPage()
    {
        ++_personalEpoch;
        _personalStop?.Cancel();
        ClearCloudInput();
        _cloudStatus = "";
    }

    private void ForgetSession()
    {
        _sessionClock?.Dispose();
        _sessionClock = null;
        _cloudSession = null;
        _cloudSection = "Files";
        _cloudRows.Clear();
        ClearCloudInput();
    }

    private void PublishPersonal()
    {
        var session = _cloudSession;
        var claim = _invitation != null;
        _bindings.Set("PersonalVisible", PersonalPage);
        _bindings.Set("PersonalSignedOut", session == null);
        _bindings.Set("PersonalSignedIn", session != null);
        _bindings.Set("PersonalClaim", claim);
        _bindings.Set("PersonalOfferClaim", !claim && !_useMail);
        _bindings.Set("PersonalUseEmail", _useMail);
        _bindings.Set("PersonalOfferEmail", !claim && !_useMail && PersonalCloudClient.EmailAvailable);
        _bindings.Set("PersonalSignInLabel", claim ? "Activate account" : "Sign in");
        _bindings.Set("PersonalHeading", session?.DisplayName ?? (claim ? "Set up your account" : "Sign in to 9to1"));
        _bindings.Set("PersonalHint", session != null ? "Signed in until " + session.ExpiresAt.ToLocalTime().ToString("t") :
            PersonalCloudClient.IsPreview ? "Local preview · sample account only" :
            claim ? "Use your private invitation. Sign-ups are closed." :
            !PersonalCloudClient.EmailAvailable ? "Private connection · enter your authenticator code." :
            _useMail ? "Enter the code sent to your verified email." :
            "Private pilot · pilot.9to1.uk · use your authenticator code.");
        _bindings.Set("PersonalShowFiles", _cloudSection == "Files");
        _bindings.Set("PersonalShowDevices", _cloudSection == "Devices");
        _bindings.Set("PersonalShowSecurity", _cloudSection == "Security");
        _bindings.Set("PersonalMethods", session?.EmailVerified == true
            ? "Authenticator app and verified email" : "Authenticator app");
        _bindings.Set("PersonalOfferVerification", session?.EmailVerified == false && PersonalCloudClient.EmailAvailable);
        _bindings.Set("PersonalEnrolling", _confirmMail);
        _bindings.Set("PersonalStatus", _cloudStatus);
        _bindings.Set("PersonalHasStatus", _cloudStatus.Length > 0);
        _bindings.Set("PersonalReady", !_cloudBusy);
        _bindings.Set("PersonalRows", _cloudRows.Select(row => new Dictionary<string, object?>
        {
            ["Key"] = row.Key, ["Target"] = row, ["Title"] = row.Title, ["Detail"] = row.Detail,
            ["Action"] = row.Action, ["Actionable"] = row.Action.Length > 0,
            ["Label"] = row.Action + " " + row.Title
        }).ToArray());
    }

    private bool PersonalAvailable(string command)
    {
        if (!PersonalPage || _cloudBusy) return false;
        return command switch
        {
            "Personal.SignIn" => _cloudSession == null,
            "Personal.Invitation" => _cloudSession == null && _invitation == null,
            "Personal.CancelClaim" => _invitation != null,
            "Personal.EmailCode" => _cloudSession == null && _invitation == null && PersonalCloudClient.EmailAvailable,
            "Personal.Totp" => _useMail,
            "Personal.Files" or "Personal.Devices" or "Personal.Security" or "Personal.SignOut" or
                "Personal.Row" => _cloudSession != null,
            "Personal.Upload" => _cloudSession != null && _cloudSection == "Files",
            "Personal.Enrol" => _cloudSession?.EmailVerified == false && PersonalCloudClient.EmailAvailable,
            "Personal.Confirm" => _confirmMail && _cloudSession?.EmailVerified == false,
            _ => false
        };
    }

    private Task RunPersonalAsync(string command, object? parameter, CancellationToken token) =>
        RunAuthorizedAsync(async admitted =>
        {
            if (!PersonalAvailable(command)) return;
            var epoch = _personalEpoch;
            using var cut = CancellationTokenSource.CreateLinkedTokenSource(admitted);
            _personalStop = cut;
            var ct = cut.Token;
            async Task Current()
            {
                ct.ThrowIfCancellationRequested();
                if (epoch != _personalEpoch || !_active || !IsAlive || !PersonalPage || !await IsAdmittedAsync(ct))
                    throw new PersonalCloudError("Reopen Settings for the current profile.", true);
                ct.ThrowIfCancellationRequested();
            }
            _cloudBusy = true;
            _cloudStatus = "Working…";
            PublishPersonal();
            try
            {
                await Current();
                await PersonalActionAsync(command, parameter, Current, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (PersonalCloudError error)
            {
                if (error.Expired) ForgetSession();
                _cloudStatus = error.Message;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            { _cloudStatus = "Couldn’t reach your account. Check the connection and try again."; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            { _cloudStatus = "The selected file is unavailable. Choose a local file you can access."; }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException)
            { _cloudStatus = "Couldn’t verify these details. Try again."; }
            finally
            {
                _personalStop = null;
                _cloudBusy = false;
                if (epoch != _personalEpoch) _cloudStatus = "";
                if (_active && IsAlive) PublishPersonal();
            }
        }, token);

    private async Task PersonalActionAsync(string command, object? parameter, Func<Task> current, CancellationToken ct)
    {
        _cloudStatus = "";
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (command == "Personal.Invitation")
        {
            await ChooseInvitationAsync(storage, current, ct);
            return;
        }
        if (command == "Personal.CancelClaim") { ClearCloudInput(); return; }
        if (command == "Personal.Totp") { _useMail = false; _cloudCode.Text = ""; return; }
        if (command is "Personal.EmailCode" or "Personal.SignIn")
        {
            var email = _cloudEmail.Text?.Trim() ?? "";
            var password = _cloudPassword.Text ?? "";
            var code = _cloudCode.Text?.Trim() ?? "";
            var name = _cloudName.Text?.Trim() ?? "";
            if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
                throw new PersonalCloudError("Enter your email address.");
            if (password.Length < 15) throw new PersonalCloudError("Enter a password with at least 15 characters.");
            if (command == "Personal.EmailCode")
            {
                await _cloud.RequestMailAsync(email, password, ct);
                await current();
                _useMail = true;
                _cloudCode.Text = "";
                _cloudStatus = "Check your email for a six-digit code. It expires in five minutes.";
                return;
            }
            if (_invitation != null && name.Length == 0) throw new PersonalCloudError("Choose a display name.");
            if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw new PersonalCloudError("Enter the six-digit code.");
            _cloudCode.Text = "";
            var signedIn = await _cloud.SignInAsync(email, password, code, _useMail, name, _invitation, ct);
            await current();
            ClearCloudInput();
            _cloudSession = signedIn;
            var ttl = signedIn.ExpiresAt - DateTimeOffset.UtcNow;
            if (ttl <= TimeSpan.Zero || ttl > TimeSpan.FromMinutes(17))
                throw new PersonalCloudError("Check your device clock and sign in again.", true);
            _sessionClock = DispatcherTimer.RunOnce(() =>
            {
                if (!ReferenceEquals(_cloudSession, signedIn) && _cloudSession?.SessionId != signedIn.SessionId) return;
                _personalStop?.Cancel();
                ForgetSession();
                _cloudStatus = "Your session expired. Sign in again.";
                if (_active && IsAlive) PublishPersonal();
            }, ttl);
            command = "Personal.Files";
        }
        var session = _cloudSession ?? throw new PersonalCloudError("Sign in again.", true);
        switch (command)
        {
            case "Personal.SignOut":
                try { await _cloud.SignOutAsync(session, ct); }
                catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException or PersonalCloudError)
                {
                    _cloudStatus = "Signed out here. The remote session will expire automatically.";
                    break;
                }
                finally { ForgetSession(); }
                _cloudStatus = "Signed out.";
                break;
            case "Personal.Files":
                await ShowFilesAsync(session, current, ct);
                break;
            case "Personal.Devices":
                await ShowDevicesAsync(session, current, ct);
                break;
            case "Personal.Security":
                _cloudSection = "Security";
                _cloudRows.Clear();
                break;
            case "Personal.Enrol":
                await _cloud.VerifyAsync(session, ct);
                await current();
                _confirmMail = true;
                _cloudStatus = "Enter the six-digit code sent to your account email.";
                break;
            case "Personal.Confirm":
                var proof = _cloudEnrol.Text?.Trim() ?? "";
                _cloudEnrol.Text = "";
                await _cloud.ConfirmAsync(session, proof, ct);
                await current();
                _cloudSession = session with { EmailVerified = true };
                _confirmMail = false;
                _cloudStatus = "Email verification is ready to use.";
                break;
            case "Personal.Upload":
                if (storage?.CanOpen != true) throw new PersonalCloudError("File selection is unavailable on this device.");
                var picks = await storage.OpenFilePickerAsync(new() { Title = "Upload to your 9to1 cloud", AllowMultiple = false });
                if (picks.Count == 0) return;
                using (var file = picks[0])
                {
                    await current();
                    await using var input = await file.OpenReadAsync();
                    await current();
                    var saved = await _cloud.UploadAsync(session, file.Name, input, ct);
                    await current();
                    await ShowFilesAsync(session, current, ct);
                    _cloudStatus = saved.Name + " uploaded.";
                }
                break;
            case "Personal.Row" when parameter is CloudRow row && _cloudRows.Any(x => ReferenceEquals(row, x)):
                if (row.Device is { } device && device.SessionId != session.SessionId)
                {
                    await _cloud.RevokeAsync(session, device.SessionId, ct);
                    await current();
                    await ShowDevicesAsync(session, current, ct);
                    _cloudStatus = "That device has been signed out.";
                }
                else if (row.File is { } item)
                    await SaveCloudCopyAsync(storage, session, item, current, ct);
                break;
        }
    }

    private async Task ChooseInvitationAsync(IStorageProvider? storage, Func<Task> current, CancellationToken ct)
    {
        if (storage?.CanOpen != true) throw new PersonalCloudError("Open your invitation on a device with a file picker.");
        var selected = await storage.OpenFilePickerAsync(new()
        {
            Title = "Open your private 9to1 invitation", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("9to1 invitation") { Patterns = ["*.9to1invite"] }]
        });
        if (selected.Count == 0) return;
        using var file = selected[0];
        await current();
        await using var stream = await file.OpenReadAsync();
        if (!stream.CanSeek || stream.Length > 65536) throw new InvalidDataException();
        var invite = await JsonSerializer.DeserializeAsync<PersonalInvitation>(stream, cancellationToken: ct);
        if (invite is not { Format: "9to1-activation-v1", Claim.Length: 43, Authenticator.Length: 32, QrPng.Length: >= 24 and < 44000 } ||
            invite.LocalOnly != PersonalCloudClient.IsPreview || invite.ExpiresAt <= DateTimeOffset.UtcNow ||
            invite.Claim.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') ||
            !invite.QrPng.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(invite.QrPng.AsSpan(16)) is < 64 or > 768 ||
            BinaryPrimitives.ReadUInt32BigEndian(invite.QrPng.AsSpan(20)) is < 64 or > 768)
            throw new PersonalCloudError("This invitation has expired or belongs to a different account service.");
        await current();
        using var pixels = new MemoryStream(invite.QrPng, writable: false);
        _qrBitmap = new Bitmap(pixels);
        _cloudQr.Source = _qrBitmap;
        _invitation = invite;
        _cloudCode.Text = "";
    }

    private async Task ShowFilesAsync(PersonalSession session, Func<Task> current, CancellationToken ct)
    {
        var rows = await _cloud.FilesAsync(session, ct);
        await current();
        _cloudSection = "Files";
        _cloudRows.Clear();
        foreach (var file in rows)
            _cloudRows.Add(new(file.Id.ToString("N"), file.Name,
                $"{file.Bytes:N0} bytes · {file.SavedAt.ToLocalTime():g}", "Save a copy", File: file));
        _cloudStatus = rows.Length == 0 ? "No files yet." : "";
    }

    private async Task ShowDevicesAsync(PersonalSession session, Func<Task> current, CancellationToken ct)
    {
        var rows = await _cloud.DevicesAsync(session, ct);
        await current();
        _cloudSection = "Devices";
        _cloudRows.Clear();
        foreach (var device in rows)
        {
            var here = device.SessionId == session.SessionId;
            _cloudRows.Add(new(device.SessionId.ToString("N"), device.DeviceName,
                (here ? "This session · " : "") + "Signed in " + device.CreatedAt.ToLocalTime().ToString("g"),
                here ? "" : "Sign out", Device: device));
        }
    }

    private async Task SaveCloudCopyAsync(IStorageProvider? storage, PersonalSession session, PersonalFile file,
        Func<Task> current, CancellationToken ct)
    {
        if (storage?.CanSave != true) throw new PersonalCloudError("Saving a copy is unavailable on this device.");
        var bytes = await _cloud.DownloadAsync(session, file, ct);
        try
        {
            await current();
            using var output = await storage.SaveFilePickerAsync(new()
            {
                Title = "Save a copy", SuggestedFileName = Path.GetFileName(file.Name), ShowOverwritePrompt = true
            });
            if (output == null) return;
            await current();
            await using var target = await output.OpenWriteAsync();
            if (target.CanSeek) target.SetLength(0);
            await target.WriteAsync(bytes, ct);
            await target.FlushAsync(ct);
            _cloudStatus = "Saved a copy.";
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
