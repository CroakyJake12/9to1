namespace HavenOS.Apps.Cards;

public sealed record CardDue(Guid CardId, int Revision, DateTimeOffset? DueAt, int IntervalDays, double Ease);
public sealed record CardSchedule(Guid SetId, long SetRevision, IReadOnlyList<CardDue> Due, int ReviewedToday);

/// <summary>SM-2 over personal evidence only. A changed card needs a fresh review.
/// Revisit, Developing and Confident map to qualities 2, 3 and 5. Repeated ratings
/// on the same local day replace that day's observation for interval purposes.</summary>
public static class CardReviewSchedule
{
    public static CardSchedule Project(CardSet set, IEnumerable<CardReviewRecord> records,
        CardTrustedCaller caller, TimeProvider clock)
    {
        CardSetOperations.Validate(set);
        if (string.IsNullOrWhiteSpace(caller.PrincipalId) || string.IsNullOrWhiteSpace(caller.SessionEvidenceId))
            throw new UnauthorizedAccessException();
        var now = clock.GetUtcNow();
        DateTime Day(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, clock.LocalTimeZone).Date;
        var today = Day(now);
        var evidence = records.Where(record => record.SetId == set.SetId &&
            record.PrincipalId == caller.PrincipalId && record.ReviewedAt <= now)
            .OrderBy(record => record.ReviewedAt).ToLookup(record => record.CardId);
        var due = new List<CardDue>();
        var reviewedToday = 0;
        foreach (var card in set.Cards.Where(card => !card.IsDeleted))
        {
            if (evidence[card.CardId].Any(record => Day(record.ReviewedAt) == today)) reviewedToday++;
            int streak = 0, interval = 0;
            double ease = 2.5;
            DateTimeOffset? dueAt = null;
            foreach (var day in evidence[card.CardId].Where(record => record.ReviewedCardRevision == card.Revision)
                .GroupBy(record => Day(record.ReviewedAt)))
            {
                var last = day.Last();
                var quality = last.Rating switch
                {
                    CardReviewRating.Red => 2, CardReviewRating.Amber => 3, CardReviewRating.Green => 5,
                    _ => throw new InvalidDataException("Invalid review rating.")
                };
                streak = quality < 3 ? 0 : streak + 1;
                interval = streak switch
                {
                    0 or 1 => 1, 2 => 6,
                    _ => (int)Math.Min(36500, Math.Round(interval * ease, MidpointRounding.AwayFromZero))
                };
                var missed = 5 - quality;
                ease = Math.Max(1.3, ease + .1 - missed * (.08 + missed * .02));
                var reviewed = last.ReviewedAt.ToUniversalTime();
                dueAt = reviewed > DateTimeOffset.MaxValue.AddDays(-interval)
                    ? DateTimeOffset.MaxValue : reviewed.AddDays(interval);
            }
            if (dueAt is null || dueAt <= now) due.Add(new(card.CardId, card.Revision, dueAt, interval, ease));
        }
        return new(set.SetId, set.Revision, due.OrderBy(item => item.DueAt).ToArray(), reviewedToday);
    }
}
