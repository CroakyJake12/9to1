using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GamesHudAttachmentRecoveryShapeTests
{
    private static readonly IReadOnlyList<GamesHudRecoveryFileEffect> Expected = GamesHudAttachmentRecoveryShape.ClosedFootprint(
        "Game.csproj", "scenes/main.scene", Sha('a'), Sha('b'), Sha('c'), Sha('d'), Sha('e'), Sha('f'));

    [Theory]
    [InlineData(0, "1000", GamesHudRecoveryProgress.OneUnrecordedEffectToInvestigate)]
    [InlineData(1, "1100", GamesHudRecoveryProgress.OneUnrecordedEffectToInvestigate)]
    [InlineData(1, "1000", GamesHudRecoveryProgress.MatchesRecordedPrefix)]
    [InlineData(4, "1111", GamesHudRecoveryProgress.MatchesRecordedPrefix)]
    [InlineData(2, "1000", GamesHudRecoveryProgress.Hold)]
    [InlineData(1, "1010", GamesHudRecoveryProgress.Hold)]
    [InlineData(1, "1110", GamesHudRecoveryProgress.Hold)]
    [InlineData(3, "1101", GamesHudRecoveryProgress.Hold)]
    public void ReportsOnlyOrderedNonterminalObservations(int durable, string shape, GamesHudRecoveryProgress result) =>
        Assert.Equal(result, GamesHudAttachmentRecoveryShape.Inspect(Expected, new(durable, false), Observe(shape)));

    [Fact]
    public void TerminalCannotBlessMissingUnknownOrReplacedOutput()
    {
        var terminal = new GamesHudRecoveryJournalCursor(4, true);
        Assert.Equal(GamesHudRecoveryProgress.MatchesTerminalRecord,
            GamesHudAttachmentRecoveryShape.Inspect(Expected, terminal, Observe("1111")));
        Assert.Equal(GamesHudRecoveryProgress.Hold, GamesHudAttachmentRecoveryShape.Inspect(Expected, terminal, Observe("1110")));
        var other = Observe("1111");
        other[3] = other[3] with { Sha256 = Sha('1') };
        Assert.Equal(GamesHudRecoveryProgress.Hold, GamesHudAttachmentRecoveryShape.Inspect(Expected, terminal, other));
        Assert.Equal(GamesHudRecoveryProgress.Hold, GamesHudAttachmentRecoveryShape.Inspect(Expected, new(3, true), Observe("1111")));
    }

    [Fact]
    public void AReadFailureIsNotAProvenAbsentTarget()
    {
        var unknown = Observe("0000");
        unknown[0] = unknown[0] with { Kind = GamesHudRecoveryObservedKind.Unavailable };
        Assert.Equal(GamesHudRecoveryProgress.Hold, GamesHudAttachmentRecoveryShape.Inspect(Expected, new(0, false), unknown));
        Assert.Throws<InvalidDataException>(() => GamesHudAttachmentRecoveryShape.ClosedFootprint(
            "Game.csproj", "../other.scene", Sha('a'), Sha('b'), Sha('c'), Sha('d'), Sha('e'), Sha('f')));
    }

    private static GamesHudRecoveryObservedFile[] Observe(string shape) => Expected.Select((item, index) =>
        shape[index] == '1' ? new GamesHudRecoveryObservedFile(item.Path, GamesHudRecoveryObservedKind.Regular, item.AfterSha256)
        : item.BeforeSha256 is { } before ? new GamesHudRecoveryObservedFile(item.Path, GamesHudRecoveryObservedKind.Regular, before)
        : new GamesHudRecoveryObservedFile(item.Path, GamesHudRecoveryObservedKind.Absent, null)).ToArray();

    private static string Sha(char digit) => new(digit, 64);
}
