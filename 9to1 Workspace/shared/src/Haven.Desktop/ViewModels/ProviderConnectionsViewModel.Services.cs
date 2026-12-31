using System.Collections.ObjectModel;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.ViewModels;

public sealed partial class ProviderConnectionsViewModel
{
    private PlannerCalendarConnections _calendarConnections = null!;
    private string _servicesStatus = "Loading connected services.";
    public ObservableCollection<ServiceConnectionItemViewModel> Services { get; } = [];
    public AsyncRelayCommand<ServiceConnectionItemViewModel> ConnectServiceCommand { get; private set; } = null!;
    public AsyncRelayCommand<ServiceConnectionItemViewModel> DisconnectServiceCommand { get; private set; } = null!;
    public string ServicesStatus { get => _servicesStatus; private set => SetProperty(ref _servicesStatus, value); }

    private void InitializeServiceConnections(PlannerCalendarConnections calendarConnections)
    {
        _calendarConnections = calendarConnections ?? throw new ArgumentNullException(nameof(calendarConnections));
        ConnectServiceCommand = new AsyncRelayCommand<ServiceConnectionItemViewModel>(ConnectServiceAsync);
        DisconnectServiceCommand = new AsyncRelayCommand<ServiceConnectionItemViewModel>(DisconnectServiceAsync);
    }

    private async Task RefreshServicesAsync()
    {
        try
        {
            var existing = Services.ToDictionary(item => item.Kind);
            var refreshed = new List<ServiceConnectionItemViewModel>();
            foreach (var state in await _calendarConnections.ReadAsync(CancellationToken.None))
            {
                if (!existing.TryGetValue(state.Kind, out var item))
                    item = new ServiceConnectionItemViewModel(state.Kind);
                item.Apply(state.Status, state.LatestAccount);
                refreshed.Add(item);
            }

            Services.Clear();
            foreach (var item in refreshed) Services.Add(item);
            var count = Services.Count(service => service.IsConnected);
            ServicesStatus = count == 1 ? "1 service connected." : $"{count} services connected.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ServicesStatus = "Connections could not be loaded. Refresh to try again.";
        }
    }

    private async Task ConnectServiceAsync(ServiceConnectionItemViewModel? item)
    {
        if (item is null) return;
        if (!item.CanConnect) return;

        try
        {
            item.IsBusy = true;
            item.Status = "Continue sign-in, MFA/CAPTCHA and consent with the provider in your browser.";
            var result = await _calendarConnections.ConnectAsync(item.Kind, false, null, CancellationToken.None);
            if (result.Succeeded)
                await RefreshServicesAsync();
            else
                item.Status = result.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            item.Status = "Sign-in did not finish. Check your account and try again.";
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    private async Task DisconnectServiceAsync(ServiceConnectionItemViewModel? item)
    {
        if (item?.AccountId is not Guid accountId) return;
        try
        {
            item.IsBusy = true;
            await _calendarConnections.DisconnectAsync(item.Kind, accountId, null, CancellationToken.None);
            await RefreshServicesAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            item.Status = "The account could not be disconnected. Refresh to check its status.";
        }
        finally
        {
            item.IsBusy = false;
        }
    }
}

public sealed class ServiceConnectionItemViewModel : ObservableObject
{
    private bool _isConfigured;
    private bool _isConnected;
    private bool _isBusy;
    private Guid? _accountId;
    private string _accountLabel = "No account connected";
    private string _connectionLabel = "Disconnected";
    private string _lastSyncLabel = "Never synced";
    private string _status = string.Empty;
    private bool _requiresReconnect;

    public ServiceConnectionItemViewModel(CalendarProviderKind kind)
    {
        Kind = kind;
        DisplayName = ServiceName(kind);
        SetupMethodLabel = "Browser sign-in";
        CapabilityLabel = "Calendar and mail";
        PermissionLabel = RequestedAccess(kind);
    }

    internal static string ServiceName(CalendarProviderKind kind) => kind switch
    {
        CalendarProviderKind.Google => "Google Calendar & Gmail",
        CalendarProviderKind.Microsoft => "Microsoft Outlook Calendar & Mail",
        _ => kind.ToString()
    };

    internal static string RequestedAccess(CalendarProviderKind kind) => kind switch
    {
        CalendarProviderKind.Google =>
            "Requests your email address, offline access, calendar management and permission to read, edit and send Gmail.",
        CalendarProviderKind.Microsoft =>
            "Requests your profile, offline access, calendar management and permission to read, edit, delete and send mail.",
        _ => "Review access with the provider before connecting."
    };

    public CalendarProviderKind Kind { get; }
    public string DisplayName { get; }
    public string SetupMethodLabel { get; }
    public string CapabilityLabel { get; }
    public string PermissionLabel { get; }
    public bool IsConfigured { get => _isConfigured; private set { if (SetProperty(ref _isConfigured, value)) OnAvailabilityChanged(); } }
    public bool IsConnected { get => _isConnected; private set { if (SetProperty(ref _isConnected, value)) OnAvailabilityChanged(); } }
    public Guid? AccountId { get => _accountId; private set { if (SetProperty(ref _accountId, value)) OnAvailabilityChanged(); } }
    public string AccountLabel { get => _accountLabel; private set => SetProperty(ref _accountLabel, value); }
    public string ConnectionLabel { get => _connectionLabel; private set => SetProperty(ref _connectionLabel, value); }
    public string LastSyncLabel { get => _lastSyncLabel; private set => SetProperty(ref _lastSyncLabel, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _isBusy; set { if (SetProperty(ref _isBusy, value)) OnAvailabilityChanged(); } }
    public bool RequiresReconnect { get => _requiresReconnect; private set { if (SetProperty(ref _requiresReconnect, value)) OnAvailabilityChanged(); } }
    public string ConnectActionLabel => RequiresReconnect ? "Reconnect" : "Connect";
    public bool CanConnect => !IsBusy && IsConfigured && (!IsConnected || RequiresReconnect);
    public bool CanDisconnect => !IsBusy && IsConnected && AccountId.HasValue;

    public void Apply(ICalendarSyncProvider provider, CalendarAccount? account) =>
        Apply(PlannerCalendarConnections.Describe(provider, account), account);

    public void Apply(PlannerCalendarProviderStatus state, CalendarAccount? account)
    {
        IsConfigured = state.IsConfigured;
        AccountId = account?.Id;
        IsConnected = state.IsConnected;
        RequiresReconnect = state.RequiresReconnect;
        ConnectionLabel = state.Label;

        AccountLabel = account is null
            ? "No account connected"
            : string.Equals(account.DisplayName, account.AccountIdentifier, StringComparison.OrdinalIgnoreCase)
                ? account.DisplayName
                : $"{account.DisplayName} - {account.AccountIdentifier}";
        LastSyncLabel = account?.LastSyncedAt is { } synced
            ? $"Last synced {synced.LocalDateTime:g}"
            : "Never synced";
        Status = state.Message;
    }

    private void OnAvailabilityChanged()
    {
        RaisePropertyChanged(nameof(ConnectActionLabel));
        RaisePropertyChanged(nameof(CanConnect));
        RaisePropertyChanged(nameof(CanDisconnect));
    }
}
