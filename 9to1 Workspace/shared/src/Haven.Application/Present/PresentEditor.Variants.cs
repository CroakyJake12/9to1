using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public enum PresentVariantDiffKind { AddedInSource, RemovedInSource, Modified }
public enum PresentMergeResolution { KeepTarget, TakeSource }

public sealed record PresentVariantDiff(
    Guid SlideId, string Title, PresentVariantDiffKind Kind,
    IReadOnlyList<string> Changes, bool IsConflict);

public sealed record PresentVariantComparison(
    string SourceName, string TargetName, string BaseName,
    IReadOnlyList<PresentVariantDiff> Diffs);

/// <summary>s8.B.c.vii variants: named branches with recorded ancestry.
/// Switching syncs the working slides into the outgoing branch first, so no
/// authored content is ever lost by navigation. Merge is one Mutate
/// transaction on the target branch; unresolved conflicts refuse the commit.</summary>
public sealed partial class PresentEditor
{
    private static readonly JsonSerializerOptions VariantJson = new(JsonSerializerDefaults.Web);

    public PresentVariantBranch ActiveVariant =>
        Document.Variants.FirstOrDefault(variant => variant.Id == Document.ActiveVariantId)
        ?? throw new InvalidOperationException("The active Present variant is unavailable.");
    public bool IsMainVariant(Guid variantId) =>
        Document.Variants.FirstOrDefault()?.Id == variantId;

    public PresentVariantBranch CreateVariant(string? name)
    {
        PresentVariantBranch created = null!;
        Mutate(() =>
        {
            var active = ActiveVariant;
            SyncActiveVariantSlides(active);
            created = new PresentVariantBranch
            {
                Name = string.IsNullOrWhiteSpace(name) ? "Variant" : name.Trim(),
                ParentVariantId = active.Id,
                BaseRevision = Document.Version,
                Revision = 1,
                Slides = CloneVariantSlides(active.Slides),
                BaseSlides = CloneVariantSlides(active.Slides)
            };
            Document.Variants.Add(created);
        });
        return created;
    }

    public PresentVariantBranch DuplicateVariant(Guid variantId, string? name)
    {
        var source = RequireVariant(variantId);
        PresentVariantBranch created = null!;
        Mutate(() =>
        {
            var slides = variantId == Document.ActiveVariantId ? Document.Slides : source.Slides;
            created = new PresentVariantBranch
            {
                Name = string.IsNullOrWhiteSpace(name) ? source.Name + " copy" : name.Trim(),
                ParentVariantId = source.ParentVariantId,
                BaseRevision = source.BaseRevision,
                Revision = 1,
                Slides = CloneVariantSlides(slides),
                BaseSlides = CloneVariantSlides(source.BaseSlides)
            };
            Document.Variants.Add(created);
        });
        return created;
    }

    public bool SwitchVariant(Guid variantId)
    {
        var target = RequireVariant(variantId);
        if (variantId == Document.ActiveVariantId || target.Archived) return false;
        Mutate(() =>
        {
            var active = ActiveVariant;
            SyncActiveVariantSlides(active);
            Document.ActiveVariantId = variantId;
            Document.Slides = CloneVariantSlides(target.Slides);
            for (var index = 0; index < Document.Slides.Count; index++) Document.Slides[index].Normalize(index);
            EnsureSelectionIsValid();
        });
        return true;
    }

    public bool RenameVariant(Guid variantId, string? name)
    {
        var variant = RequireVariant(variantId);
        var next = (name ?? string.Empty).Trim();
        if (next.Length == 0 || string.Equals(variant.Name, next, StringComparison.Ordinal)) return false;
        Mutate(() => variant.Name = next);
        return true;
    }

    public bool ArchiveVariant(Guid variantId)
    {
        var variant = RequireVariant(variantId);
        if (variantId == Document.ActiveVariantId || IsMainVariant(variantId) || variant.Archived) return false;
        Mutate(() => variant.Archived = true);
        return true;
    }

    /// <summary>Read-only three-way comparison using the target branch's
    /// recorded base (or the source's when the target has none).</summary>
    public PresentVariantComparison CompareVariants(Guid sourceId, Guid targetId)
    {
        var source = RequireVariant(sourceId);
        var target = RequireVariant(targetId);
        var baseSlides = (target.BaseSlides.Count > 0 ? target.BaseSlides : source.BaseSlides)
            .ToDictionary(slide => slide.Id);
        var sourceSlides = SlidesOf(source).ToDictionary(slide => slide.Id);
        var targetSlides = SlidesOf(target).ToDictionary(slide => slide.Id);
        var diffs = new List<PresentVariantDiff>();
        foreach (var slideId in sourceSlides.Keys.Union(targetSlides.Keys).Union(baseSlides.Keys).OrderBy(id => id))
        {
            var inSource = sourceSlides.TryGetValue(slideId, out var sourceSlide);
            var inTarget = targetSlides.TryGetValue(slideId, out var targetSlide);
            baseSlides.TryGetValue(slideId, out var baseSlide);
            if (inSource && !inTarget)
            {
                diffs.Add(new(slideId, TitleOf(sourceSlide!), PresentVariantDiffKind.AddedInSource,
                    ["Slide added"], false));
                continue;
            }
            if (!inSource && inTarget)
            {
                diffs.Add(new(slideId, TitleOf(targetSlide!), PresentVariantDiffKind.RemovedInSource,
                    ["Slide removed in source"], false));
                continue;
            }
            if (!inSource || !inTarget) continue;
            var changes = DescribeChanges(baseSlide, sourceSlide!, targetSlide!);
            if (changes.Count == 0) continue;
            var sourceChanged = baseSlide is null || DescribeChanges(baseSlide, sourceSlide!, baseSlide).Count > 0;
            var targetChanged = baseSlide is null || DescribeChanges(baseSlide, targetSlide!, baseSlide).Count > 0;
            var conflict = sourceChanged && targetChanged
                && !string.Equals(SerializeSlide(sourceSlide!), SerializeSlide(targetSlide!), StringComparison.Ordinal);
            diffs.Add(new(slideId, TitleOf(targetSlide!), PresentVariantDiffKind.Modified, changes, conflict));
        }
        // Preserve source order for readability.
        var orderedIds = SlidesOf(source).Select(slide => slide.Id)
            .Concat(SlidesOf(target).Select(slide => slide.Id)).Distinct().ToArray();
        diffs = diffs.OrderBy(diff => Array.IndexOf(orderedIds, diff.SlideId)).ToList();
        return new PresentVariantComparison(source.Name, target.Name,
            (target.BaseSlides.Count > 0 ? target : source).Name, diffs);
    }

    /// <summary>Applies the included comparison changes to the target branch
    /// as one revision-checked transaction. Refuses (no write) when an
    /// included conflict has no resolution. Returns false without writing.</summary>
    public bool ApplyMerge(Guid sourceId, Guid targetId,
        IReadOnlyCollection<Guid> includedSlideIds,
        IReadOnlyDictionary<Guid, PresentMergeResolution>? resolutions = null)
    {
        var source = RequireVariant(sourceId);
        var target = RequireVariant(targetId);
        if (sourceId == targetId || includedSlideIds.Count == 0) return false;
        var comparison = CompareVariants(sourceId, targetId);
        var included = comparison.Diffs.Where(diff => includedSlideIds.Contains(diff.SlideId)).ToArray();
        if (included.Length == 0) return false;
        // Included conflicts need an explicit TakeSource/KeepTarget choice;
        // KeepTarget is a valid explicit choice, absence is not.
        if (included.Any(diff => diff.IsConflict
                && (resolutions is null || !resolutions.ContainsKey(diff.SlideId)))) return false;
        var sourceSlides = SlidesOf(source).ToDictionary(slide => slide.Id);
        var sourceOrder = SlidesOf(source).Select(slide => slide.Id).ToArray();
        Mutate(() =>
        {
            var working = targetId == Document.ActiveVariantId
                ? Document.Slides
                : (target.Slides = CloneVariantSlides(target.Slides));
            foreach (var diff in included)
            {
                switch (diff.Kind)
                {
                    case PresentVariantDiffKind.AddedInSource:
                        if (sourceSlides.TryGetValue(diff.SlideId, out var added))
                        {
                            var insertAt = Math.Min(Array.IndexOf(sourceOrder, diff.SlideId), working.Count);
                            if (insertAt < 0) insertAt = working.Count;
                            working.Insert(insertAt, CloneVariantSlide(added));
                        }
                        break;
                    case PresentVariantDiffKind.RemovedInSource:
                        working.RemoveAll(slide => slide.Id == diff.SlideId);
                        break;
                    case PresentVariantDiffKind.Modified:
                        if (diff.IsConflict
                            && (resolutions is null || resolutions.GetValueOrDefault(diff.SlideId) == PresentMergeResolution.KeepTarget))
                            break;
                        var index = working.FindIndex(slide => slide.Id == diff.SlideId);
                        if (index >= 0 && sourceSlides.TryGetValue(diff.SlideId, out var replacement))
                            working[index] = CloneVariantSlide(replacement);
                        break;
                }
            }
            if (targetId == Document.ActiveVariantId)
                Document.Slides = working;
            else
                target.Slides = working;
            target.Revision++;
            // Document.Version is owned by the repository save path (it must
            // equal the persisted revision at save time); do not bump it here
            // or the next save fails its revision check.
            EnsureSelectionIsValid();
        });
        return true;
    }

    private IReadOnlyList<PresentSlide> SlidesOf(PresentVariantBranch branch) =>
        branch.Id == Document.ActiveVariantId ? Document.Slides : branch.Slides;

    private void SyncActiveVariantSlides(PresentVariantBranch active) =>
        active.Slides = CloneVariantSlides(Document.Slides);

    private PresentVariantBranch RequireVariant(Guid variantId) =>
        Document.Variants.FirstOrDefault(variant => variant.Id == variantId)
        ?? throw new ArgumentOutOfRangeException(nameof(variantId), "Unknown Present variant.");

    private static string TitleOf(PresentSlide slide) =>
        string.IsNullOrWhiteSpace(slide.Title) ? "Untitled slide" : slide.Title.Trim();

    private static string SerializeSlide(PresentSlide slide) =>
        JsonSerializer.Serialize(slide, VariantJson);

    private static PresentSlide CloneVariantSlide(PresentSlide slide) =>
        JsonSerializer.Deserialize<PresentSlide>(SerializeSlide(slide), VariantJson)
        ?? throw new InvalidDataException("A variant slide could not be copied.");

    private static List<PresentSlide> CloneVariantSlides(IEnumerable<PresentSlide> slides) =>
        slides.Select(CloneVariantSlide).ToList();

    private static List<string> DescribeChanges(PresentSlide? baseline, PresentSlide source, PresentSlide target)
    {
        var changes = new List<string>();
        if (baseline is null)
        {
            changes.Add("Slide content differs from base");
            return changes;
        }
        if (baseline.Title != source.Title || baseline.Title != target.Title)
            changes.Add("Title changed");
        if (baseline.SpeakerNotes != source.SpeakerNotes || baseline.SpeakerNotes != target.SpeakerNotes)
            changes.Add("Speaker notes changed");
        if (baseline.Transition.Kind != source.Transition.Kind || baseline.Transition.Kind != target.Transition.Kind
            || Math.Abs(baseline.Transition.DurationSeconds - source.Transition.DurationSeconds) > .001
            || Math.Abs(baseline.Transition.DurationSeconds - target.Transition.DurationSeconds) > .001)
            changes.Add("Transition changed");
        if (baseline.Hidden != source.Hidden || baseline.Hidden != target.Hidden)
            changes.Add("Hidden/skipped changed");
        var baselineElements = baseline.Elements.ToDictionary(element => element.Id);
        foreach (var element in source.Elements.Concat(target.Elements).DistinctBy(element => element.Id))
        {
            if (!baselineElements.TryGetValue(element.Id, out var original))
            {
                changes.Add("Object added");
                continue;
            }
            var inSource = source.Elements.FirstOrDefault(item => item.Id == element.Id);
            var inTarget = target.Elements.FirstOrDefault(item => item.Id == element.Id);
            if (inSource is null || inTarget is null) { changes.Add("Object removed"); continue; }
            if (inSource.Text != original.Text || inTarget.Text != original.Text) changes.Add("Object text changed");
            if (Math.Abs(inSource.X - original.X) > .001 || Math.Abs(inSource.Y - original.Y) > .001
                || Math.Abs(inSource.Width - original.Width) > .001 || Math.Abs(inSource.Height - original.Height) > .001
                || Math.Abs(inTarget.X - original.X) > .001 || Math.Abs(inTarget.Y - original.Y) > .001
                || Math.Abs(inTarget.Width - original.Width) > .001 || Math.Abs(inTarget.Height - original.Height) > .001)
                changes.Add("Object position/size changed");
        }
        if (source.Elements.Count != baseline.Elements.Count || target.Elements.Count != baseline.Elements.Count)
        {
            // Add/remove already reported per element above when ids differ;
            // a pure count change with no id change is order-only.
            if (changes.Count == 0) changes.Add("Slide order/content changed");
        }
        return changes.Distinct().ToList();
    }
}
