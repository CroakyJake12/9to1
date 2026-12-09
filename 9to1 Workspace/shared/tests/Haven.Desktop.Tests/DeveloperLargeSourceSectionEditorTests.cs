using Haven.Desktop.Services;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class DeveloperLargeSourceSectionEditorTests
{
    [Theory]
    [InlineData(0, "\uFEFFbefore\r\n", "after\nsecond\n", "\uFEFFafter\r\nsecond\r\n")]
    [InlineData(12, "before\n", "after\r\nsecond\r\n", "after\nsecond\n")]
    [InlineData(16, "before\r", "after\nsecond\n", "after\rsecond\r")]
    [InlineData(43, "one\r\ntwo\n", "edited\r\ntwo\n", "edited\r\ntwo\n")]
    public void Saves_the_selected_text_with_its_original_encoding_and_line_endings(long offset, string before, string edited, string expected)
    {
        Assert.Equal(expected, DeveloperManualSourceReadOwner.OriginalSelectedText.NormalizeEditedSection(offset, before, edited));
    }

    [Fact]
    public void Refuses_silent_mixed_line_ending_conversion()
    {
        Assert.Throws<InvalidDataException>(() => DeveloperManualSourceReadOwner.OriginalSelectedText.NormalizeEditedSection(10,
            "one\r\ntwo\n", "edited\ntwo\n"));
    }
}
