namespace Haven.Application;

public enum StoryStepKind { Information, Choice, Checkpoint, Outcome }

public sealed record StoryRoute(Guid Id, string Label, Guid Target, Guid? RequiresVisit = null);
public sealed record StoryStep(Guid Id, StoryStepKind Kind, string Title, string Body, StoryRoute[] Routes);

/// <summary>Route identity and destination never depend on outline order.
/// Drafts may be incomplete. Readers only see validated immutable publications.</summary>
public sealed record StorySequence(Guid Id, int Revision, string Title, Guid? Start, StoryStep[] Steps)
{
    public static StorySequence Create(string title) => new(Guid.NewGuid(), 1, Name(title), null, []);

    private static string Name(string name) => name.Trim() is { Length: > 0 and <= 120 } value
        ? value : throw new InvalidOperationException("Enter a title or label of up to 120 characters.");

    public StoryStep Step(Guid id) => Steps.SingleOrDefault(item => item.Id == id)
        ?? throw new InvalidOperationException("Choose an existing step.");

    private StorySequence Edit(StoryStep step) => this with
    {
        Revision = checked(Revision + 1),
        Steps = Steps.Select(item => item.Id == step.Id ? step : item).ToArray()
    };

    public StorySequence SaveStep(Guid? selected, StoryStepKind kind, string title, string body)
    {
        if (body.Length > 8000) throw new InvalidOperationException("Keep each step to 8,000 characters.");
        var clean = Name(title);
        if (selected is Guid id) return Edit(Step(id) with { Title = clean, Body = body });
        if (!Enum.IsDefined(kind) || Steps.Length >= 128) throw new InvalidOperationException("A story supports up to 128 steps.");
        var step = new StoryStep(Guid.NewGuid(), kind, clean, body, []);
        return this with { Revision = checked(Revision + 1), Steps = [.. Steps, step], Start = Start ?? step.Id };
    }

    public StorySequence SetStart(Guid id) => this with { Start = Step(id).Id, Revision = checked(Revision + 1) };

    public StorySequence Move(Guid id, int delta)
    {
        var index = Array.IndexOf(Steps, Step(id));
        var target = index + delta;
        if (target < 0 || target >= Steps.Length) throw new InvalidOperationException("Choose a different position.");
        var order = Steps.ToArray();
        (order[target], order[index]) = (order[index], order[target]);
        return this with { Steps = order, Revision = checked(Revision + 1) };
    }

    public StorySequence Remove(Guid id)
    {
        _ = Step(id);
        if (Steps.Any(step => step.Routes.Any(route => route.Target == id || route.RequiresVisit == id)))
            throw new InvalidOperationException("Remove the incoming routes and conditions first.");
        return this with { Revision = checked(Revision + 1), Start = Start == id ? null : Start,
            Steps = Steps.Where(step => step.Id != id).ToArray() };
    }

    public StorySequence Connect(Guid source, Guid target, string label, Guid? requiresVisit)
    {
        var step = Step(source);
        _ = Step(target);
        if (requiresVisit.HasValue) _ = Step(requiresVisit.Value);
        if (source == target || step.Kind == StoryStepKind.Outcome)
            throw new InvalidOperationException("Choose another destination or source.");
        if (step.Kind != StoryStepKind.Choice && (step.Routes.Length != 0 || requiresVisit.HasValue))
            throw new InvalidOperationException("Only a Choice step can have multiple or conditional routes.");
        var clean = step.Kind == StoryStepKind.Choice ? Name(label) : "Continue";
        if (step.Routes.Length >= 16 || step.Routes.Any(item => string.Equals(item.Label, clean, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Choose a distinct answer label. A step supports up to 16 choices.");
        return Edit(step with { Routes = [.. step.Routes, new(Guid.NewGuid(), clean, target, requiresVisit)] });
    }

    public StorySequence ChangeRoute(Guid source, Guid routeId, Guid target, string label, Guid? condition)
    {
        var step = Step(source);
        var order = Array.FindIndex(step.Routes, route => route.Id == routeId);
        if (order < 0) throw new InvalidOperationException("Choose a current route.");
        var edited = Disconnect(source, routeId).Connect(source, target, label, condition);
        var routes = step.Routes.ToArray();
        routes[order] = edited.Step(source).Routes[^1] with { Id = routeId };
        return Edit(step with { Routes = routes });
    }

    public StorySequence MoveRoute(Guid source, Guid routeId, int delta)
    {
        var step = Step(source);
        var order = Array.FindIndex(step.Routes, route => route.Id == routeId);
        var target = order + delta;
        if (order < 0 || target < 0 || target >= step.Routes.Length)
            throw new InvalidOperationException("Choose another choice position.");
        var routes = step.Routes.ToArray();
        (routes[target], routes[order]) = (routes[order], routes[target]);
        return Edit(step with { Routes = routes });
    }

    public StorySequence Disconnect(Guid source, Guid routeId)
    {
        var step = Step(source);
        if (!step.Routes.Any(item => item.Id == routeId)) throw new InvalidOperationException("Choose a current route.");
        return Edit(step with { Routes = step.Routes.Where(item => item.Id != routeId).ToArray() });
    }

    public bool IsValid() => Id != Guid.Empty && Revision > 0 && Title is { Length: > 0 and <= 120 } &&
        Steps is { Length: <= 128 } && Steps.All(step => step is not null && step.Id != Guid.Empty &&
            Enum.IsDefined(step.Kind) && step.Title is { Length: > 0 and <= 120 } && step.Body is { Length: <= 8000 } &&
            step.Routes is { Length: <= 16 } && step.Routes.All(route => route is not null && route.Id != Guid.Empty &&
                route.Label is { Length: > 0 and <= 120 })) &&
        Steps.DistinctBy(step => step.Id).Count() == Steps.Length &&
        (Start == null || Steps.Any(step => step.Id == Start)) &&
        Steps.SelectMany(step => step.Routes).All(route => Steps.Any(step => step.Id == route.Target) &&
            (route.RequiresVisit == null || Steps.Any(step => step.Id == route.RequiresVisit))) &&
        Steps.SelectMany(step => step.Routes).DistinctBy(route => route.Id).Count() == Steps.Sum(step => step.Routes.Length);

    public void ValidateForReading()
    {
        if (!IsValid() || Start is not Guid first) throw new InvalidOperationException("Choose a starting step.");
        var visiting = new HashSet<Guid>();
        var visited = new HashSet<Guid>();
        void Walk(Guid id)
        {
            if (visited.Contains(id)) return;
            var step = Step(id);
            if (!visiting.Add(id)) throw new InvalidOperationException($"Remove the loop at “{step.Title}”.");
            if (step.Kind == StoryStepKind.Outcome ? step.Routes.Length != 0 :
                step.Kind == StoryStepKind.Choice ? step.Routes.Length < 2 || step.Routes.All(route => route.RequiresVisit != null) :
                step.Routes.Length != 1 || step.Routes[0].RequiresVisit != null)
                throw new InvalidOperationException($"Check “{step.Title}”. Choices need two answers including an unconditional route. Other non-terminal steps need one continuation.");
            foreach (var route in step.Routes)
            {
                if (route.RequiresVisit is Guid required) _ = Step(required);
                Walk(route.Target);
            }
            visiting.Remove(id);
            visited.Add(id);
        }
        Walk(first);
        if (Steps.FirstOrDefault(step => !visited.Contains(step.Id)) is { } missing)
            throw new InvalidOperationException($"Connect “{missing.Title}” to the story or remove it.");

        // A structural path alone cannot prove a conditional route is playable.
        // Merge histories only if every referenced visit flag agrees. Bound the
        // work even for an imported draft with many independent branches.
        var requiredVisits = Steps.SelectMany(step => step.Routes).Where(route => route.RequiresVisit.HasValue)
            .Select(route => route.RequiresVisit!.Value).Distinct().Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => UInt128.One << pair.index);
        if (requiredVisits.Count == 0) return;
        var reached = new HashSet<Guid>();
        var seen = new HashSet<(Guid Step, UInt128 Flags)>();
        var byId = Steps.ToDictionary(step => step.Id);
        void Explore(Guid id, UInt128 flags)
        {
            flags |= requiredVisits.GetValueOrDefault(id);
            if (!seen.Add((id, flags))) return;
            if (seen.Count > 8192)
                throw new InvalidOperationException("Simplify the visit conditions before publishing this story.");
            foreach (var route in byId[id].Routes)
            {
                if (route.RequiresVisit is Guid required && (flags & requiredVisits[required]) == UInt128.Zero) continue;
                reached.Add(route.Id);
                Explore(route.Target, flags);
            }
        }
        Explore(first, UInt128.Zero);
        foreach (var step in Steps)
            foreach (var route in step.Routes)
                if (!reached.Contains(route.Id))
                    throw new InvalidOperationException($"“{route.Label}” in “{step.Title}” can never appear. Check the visit condition.");
    }
}

public sealed record StoryAttempt(Guid Id, StorySequence Publication, Guid[] Path, Guid[] Answers)
{
    public static StoryAttempt Begin(StorySequence publication)
    {
        publication.ValidateForReading();
        return new(Guid.NewGuid(), publication, [publication.Start!.Value], []);
    }

    public StoryStep Current() => Publication.Step(Path[^1]);
    public bool Available(StoryRoute route) => route.RequiresVisit is not Guid required || Path.Contains(required);

    public StoryAttempt Follow(Guid routeId)
    {
        var route = Current().Routes.SingleOrDefault(item => item.Id == routeId);
        if (route is null || !Available(route) || Path.Contains(route.Target))
            throw new InvalidOperationException("This route is no longer available.");
        return this with { Path = [.. Path, route.Target], Answers = [.. Answers, routeId] };
    }
}

public sealed record StoryBook(StorySequence Draft, StorySequence? Published, StoryAttempt? Attempt)
{
    // A fresh start keeps earlier responses pinned to the exact publication.
    // Older shelves without this member start with an empty history.
    public StoryAttempt[] Previous { get; init; } = [];
}
public sealed record StoryShelf(int Version, StoryBook[] Books)
{
    public bool IsValid()
    {
        if (Version != 1 || Books is not { Length: <= 64 }) return false;
        var ids = new HashSet<Guid>();
        try
        {
            foreach (var book in Books)
            {
                if (book?.Draft is not { } draft || !draft.IsValid() || !ids.Add(draft.Id)) return false;
                if (book.Previous is null || book.Attempt is null && book.Previous.Length != 0) return false;
                if (book.Published is not { } published)
                {
                    if (book.Attempt != null) return false;
                    continue;
                }
                published.ValidateForReading();
                if (published.Id != draft.Id || published.Revision > draft.Revision) return false;
                if (book.Attempt is not { } current) continue;
                var attempts = new HashSet<Guid>();
                foreach (var attempt in book.Previous.Append(current))
                {
                    if (attempt is null || !attempts.Add(attempt.Id)) return false;
                    if (attempt.Id == Guid.Empty || attempt.Publication is null || attempt.Publication.Id != draft.Id ||
                        attempt.Publication.Revision > published.Revision || attempt.Path is not { Length: > 0 and <= 128 } ||
                        attempt.Answers is null || attempt.Answers.Length != attempt.Path.Length - 1) return false;
                    var cursor = StoryAttempt.Begin(attempt.Publication);
                    if (cursor.Path[0] != attempt.Path[0]) return false;
                    foreach (var target in attempt.Path.Skip(1))
                    {
                        var route = cursor.Current().Routes.FirstOrDefault(r => r.Target == target && r.Id == attempt.Answers[cursor.Answers.Length] && cursor.Available(r));
                        if (route is null) return false;
                        cursor = cursor.Follow(route.Id);
                    }
                }
            }
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }
}
