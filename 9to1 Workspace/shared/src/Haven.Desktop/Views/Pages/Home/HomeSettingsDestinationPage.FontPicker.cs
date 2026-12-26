using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CakeOS.Cui.Themes.Fonts;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private async Task ImportFontAsync(CancellationToken token)
    {
        if (!CanEditFonts || FontLibrary is not { CanImport: true } library) return;
        var generation = _generation;
        bool Current() => IsAlive && _active && !_unavailable && _category == "fonts" && generation == _generation;
        _fontImporting = true;
        _fontNotice = "";
        try
        {
            RefreshFontSettings();
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
            {
                _fontNotice = "The file picker is unavailable on this device.";
                return;
            }
            IStorageFile? selection;
            try
            {
                var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Add a font to 9to1",
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Fonts") { Patterns = ["*.ttf", "*.otf", "*.TTF", "*.OTF"] }]
                });
                selection = picked.FirstOrDefault();
                foreach (var extra in picked.Skip(1)) extra.Dispose();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _fontNotice = "Couldn’t open the font picker. Check file access and try again.";
                return;
            }
            using var file = selection;
            if (file is null || !Current() || !await IsAdmittedAsync(token) || !Current()) return;
            token.ThrowIfCancellationRequested();
            LocalFontImportResult result;
            try
            {
                await using var source = await file.OpenReadAsync();
                if (!Current()) return;
                result = await library.ImportAsync(source, file.Name, token);
            }
            catch (CuiFontLibraryException error)
            {
                _fontNotice = error.Code switch
                {
                    "FONT_STYLE_CONFLICT" => "This style is already available. Choose a different weight or style.",
                    "FONT_FAMILY_RESERVED" or "FONT_FAMILY_CONFLICT" => "A font with this name is already available.",
                    "FONT_TOO_LARGE" => "Choose a font file under 64 MB.",
                    "FONT_LIBRARY_LIMIT" => "The local font library has reached its size limit.",
                    "FONT_STORE_CHANGED" or "FONT_ACTIVATION_PENDING" => error.Message,
                    "FONT_ENGINE_UNAVAILABLE" => "Fonts are unavailable. Reopen 9to1 and try again.",
                    "FONT_STORE_UNSAFE" or "FONT_STORE_CONFLICT" or "FONT_STORE_READONLY" =>
                        "Couldn’t update this profile’s font library. Existing fonts were kept.",
                    _ => "Choose a valid single-font TTF or OTF file."
                };
                return;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                _fontNotice = "Couldn’t add this font. Check access to the file and this profile’s storage.";
                return;
            }

            if (!Current() || !await IsAdmittedAsync(token) || !Current()) return;
            if (!result.AlreadyPresent) _source.Context.RefreshFontResources();
            _fontScope = "Added";
            _fontPage = 0;
            _fontQuery.Text = "";
            _fontNotice = result.AlreadyPresent ? result.Font.FamilyName + " was already added."
                : result.Font.FamilyName + " is now available in 9to1.";
        }
        finally
        {
            _fontImporting = false;
            if (Current()) RefreshFontSettings();
            else _fontNotice = "";
        }
    }
}
