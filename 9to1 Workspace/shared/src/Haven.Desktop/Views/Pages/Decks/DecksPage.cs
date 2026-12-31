using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using HavenOS.Apps.Cards;
using HavenOS.Apps.Cards.CUI;
using HavenOS.Apps.Cards.HomeIntegration;

namespace Haven.Desktop.Views.Pages.Decks;

/// <summary>Files owns the picker, write approval and durable export receipt.</summary>
public interface IDecksPackageFiles
{
    Task<Stream?> OpenAnkiAsync(CancellationToken token);
    Task<bool> SaveAnkiAsync(string title, ReadOnlyMemory<byte> package, CancellationToken token);
}

/// <summary>One tab and one actor-scoped catalogue for Decks and historical Cards links.
/// The host supplies a private directory and revokes this page when the session changes.</summary>
public sealed partial class DecksPage : CuiContainerControl, ICardCuiCardCreator, ICardCuiRichEditor
{
    private readonly CuiThemePreferenceContext _theme;
    private readonly Func<Guid, CardCuiWorkspace> _compose;
    private readonly DecksCuiWorkspace _collection;
    private readonly CuiControlLoader _collectionLoader;
    private readonly Control _overview;
    private readonly CancellationTokenSource _lifetime = new();
    private CuiControlLoader? _setLoader;
    private CardCuiWorkspace? _set;
    private Control? _reader;
    private CuiContainerControl? _card;
    private CardSide? _displayed;
    private bool _disposed;

    public DecksPage(string privateDirectory, CuiThemePreferenceContext theme, ICardTrustedCallerSource callers,
        ICardMutationAdmission admission, ICardStudyTopicAuthority topics, ICardStudyEvidenceOwner study,
        ICardCuiSetCatalogue authorisedCatalogue, Func<Task<string>> currentOwnerScope, ICardCuiDeleteReviewer? deletion = null,
        ICardCuiTopicCatalogue? topicCatalogue = null, IDecksPackageFiles? files = null,
        ICardCuiRichEditor? editor = null, ICardCuiCardCreator? creator = null) : base("Overlay")
    {
        _theme = theme;
        _compose = id => CardProductionCui.Create(privateDirectory, callers, admission, topics, study,
            () => id, editor ?? this, creator ?? this, deletion, topicCatalogue: topicCatalogue);
        _collection = new DecksCuiWorkspace(authorisedCatalogue, currentOwnerScope)
        {
            Schedule = new DecksScheduleSource(privateDirectory, callers, TimeProvider.System),
            ShowSet = OpenSetAsync,
            ProjectText = CardSideComposition.PlainProjection,
            LoadPackageDraft = files is null ? null : async token =>
            {
                await using var stream = await files.OpenAnkiAsync(token);
                return stream is null ? null : await DecksAnkiPackage.ReadAsync(stream, token);
            },
            SavePackage = files is null ? null : async (set, token) =>
                await files.SaveAnkiAsync(set.Title, await DecksAnkiPackage.WriteAsync(set, token), token)
        };
        _collectionLoader = Loader();
        _collectionLoader.SetBindingContext(_collection);
        _collectionLoader.SetActionDispatcher(_collection);
        _overview = _collectionLoader.Load(DecksCuiWorkspace.LoadDocument()) ?? throw new InvalidDataException();
        _collectionLoader.WireBindings(_overview);
        AddChild(_overview);
    }

    private CuiControlLoader Loader()
    {
        var loader = new CuiControlLoader();
        loader.SetThemePreferenceContext(_theme);
        return loader;
    }

    public async Task OpenAsync(string route, Guid? setId, CancellationToken token)
    {
        if (route is not ("decks" or "cards" or "cards-study" or "cards-review" or "cards-edit"))
            throw new ArgumentException("Unknown Decks route.", nameof(route));
        if (_set is not null) throw new InvalidOperationException("Return to your collection first.");
        if (setId is { } id)
        {
            await OpenSetAsync(id, token);
            // Even an old edit link opens the correct set in View. Switching
            // mode requires the learner's explicit Edit control.
        }
        else await _collection.DispatchAsync("9to1.Decks.Refresh", null, token);
    }

    private async Task OpenSetAsync(Guid id, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var set = _compose(id);
        await set.DispatchAsync("9to1.Cards.Open", null, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        if (set.SetId != id || _set is not null) throw new InvalidOperationException("Set unavailable.");
        var loader = Loader();
        set.BackRequested += BackAsync;
        loader.SetBindingContext(set);
        loader.SetActionDispatcher(set);
        loader.BindAuthoredControl("deck-card", _ => _card = new CuiContainerControl("Vertical Stack") { Focusable = true });
        var view = loader.Load(CardCuiWorkspace.LoadDocument()) ?? throw new InvalidDataException();
        loader.WireBindings(view);
        view.SizeChanged += (_, change) => set.SetCompact(change.NewSize.Width < 720);
        _reader = view;
        _set = set;
        _setLoader = loader;
        set.PropertyChanged += UpdateCard;
        _overview.IsVisible = false;
        AddChild(view);
        UpdateCard(set, new(null));
        _card?.Focus();
    }

    private async Task BackAsync(CancellationToken token)
    {
        if (_reader is null || _set is null) return;
        _set.PropertyChanged -= UpdateCard;
        _set.BackRequested -= BackAsync;
        _set = null;
        RemoveChild(_reader);
        _reader = _card = null;
        _displayed = null;
        var retiring = _setLoader!;
        _setLoader = null;
        _overview.IsVisible = true;
        // Let the dispatch that triggered Back finish before retiring its loader.
        try { await _collection.DispatchAsync("9to1.Decks.Refresh", null, token); }
        finally { Avalonia.Threading.Dispatcher.UIThread.Post(retiring.Dispose); }
    }

    private void UpdateCard(object? sender, PropertyChangedEventArgs args)
    {
        if (_set is null || _card is null || _set.IsBusy || _disposed) return;
        if (ReferenceEquals(_displayed, _set.CurrentSide) && _card.AuthoredChildren.Count > 0) return;
        foreach (var child in _card.AuthoredChildren.ToArray()) _card.RemoveChild(child);
        _displayed = _set.CurrentSide;
        _card.AddChild(RenderSide(_displayed, _set.SideLabel == "Front"));
        _card.KeyDown -= OnCardKey;
        _card.KeyDown += OnCardKey;
        _card.PointerReleased -= OnCardClick;
        _card.PointerReleased += OnCardClick;
    }

    private void OnCardClick(object? sender, PointerReleasedEventArgs args)
    {
        if (_set is not { IsEditing: false } set || args.Source is TextBox || args.InitialPressMouseButton != MouseButton.Left) return;
        _card?.Focus();
        args.Handled = set.Navigate(CardNavigationInput.Flip);
    }

    private async void OnCardKey(object? sender, KeyEventArgs args)
    {
        if (_set is not { IsEditing: false, IsBusy: false } set || _card?.IsFocused != true ||
            args.KeyModifiers != KeyModifiers.None) return;
        var action = args.Key switch
        {
            Key.D1 or Key.NumPad1 => "9to1.Cards.RateRed",
            Key.D2 or Key.NumPad2 => "9to1.Cards.RateAmber",
            Key.D3 or Key.NumPad3 => "9to1.Cards.RateGreen",
            _ => null
        };
        if (action is not null && set.CanRate)
        {
            args.Handled = true;
            try { await set.DispatchAsync(action, null, _lifetime.Token); }
            catch (OperationCanceledException) when (_disposed) { }
            return;
        }
        CardNavigationInput? input = args.Key switch
        {
            Key.Up => CardNavigationInput.ArrowUp, Key.Down => CardNavigationInput.ArrowDown,
            Key.Left => CardNavigationInput.ArrowLeft, Key.Right => CardNavigationInput.ArrowRight,
            Key.Space => CardNavigationInput.Flip, _ => null
        };
        if (input is { } navigation) args.Handled = set.Navigate(navigation);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        if (_set is not null)
        {
            _set.PropertyChanged -= UpdateCard;
            _set.BackRequested -= BackAsync;
        }
        _setLoader?.Dispose();
        _collectionLoader.Dispose();
        _lifetime.Dispose();
        base.Dispose();
    }
}
