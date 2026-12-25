using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltrastarDJ.App.Services;
using UltrastarDJ.App.Localization;

namespace UltrastarDJ.App.ViewModels;

/// <summary>Songbook panel: start/stop the guest server, show the URLs, manage the party PIN.</summary>
public sealed partial class SongbookPanelViewModel : ViewModelBase, IDisposable
{
    private readonly SongbookService _songbook;
    private readonly NotificationService _notifications;
    private bool _loading;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChangeConnect), nameof(IsConnecting), nameof(ShowAddress), nameof(ShowPublicStatus))] private bool _isRunning;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChangeConnect), nameof(IsConnecting), nameof(ShowAddress), nameof(ShowPublicStatus))] private bool _busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsConnecting), nameof(ShowAddress), nameof(ShowPublicStatus))] private bool _publicConnecting;
    /// <summary>The one address the QR code holds (as on the game display): Wi-Fi's best one, or the public link once up.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGuestUrl))] private string? _guestUrl;
    public bool HasGuestUrl => GuestUrl is not null;

    /// <summary>Starting (Wi-Fi: a moment; public link: until Cloudflare answers) or reconnecting: a spinner instead of the address.</summary>
    public bool IsConnecting => (Busy && !IsRunning) || (IsRunning && PublicConnecting);
    public bool ShowAddress => IsRunning || IsConnecting;
    /// <summary>Why the link failed (or was lost); while connecting, the spinner's line says it.</summary>
    public bool ShowPublicStatus => !IsConnecting && PublicStatus.Length > 0;
    public string ConnectingText => PublicStatus.Length > 0 ? PublicStatus : L.T("songbook.connecting");

    /// <summary>Wi-Fi or public link is chosen while the songbook is stopped: switching under running guests' phones would cut them off.</summary>
    public bool CanChangeConnect => !Busy && !IsRunning;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PublicWithoutPin))] private bool _pinEnabled;
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _requestsOpen;
    [ObservableProperty] private string _connectVia = WifiChoice;
    [ObservableProperty] private string _publicUrl = "";
    [ObservableProperty] private string _publicStatus = "";
    [ObservableProperty] private string _pin = "";
    [ObservableProperty] private string _port = "";
    [ObservableProperty] private string _urls = "";

    public SongbookPanelViewModel(SongbookService songbook, NotificationService notifications)
    {
        _songbook = songbook;
        _notifications = notifications;
        _songbook.Changed += OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        _loading = true;
        IsRunning = _songbook.IsRunning;
        PinEnabled = _songbook.PinEnabled;
        AutoStart = _songbook.AutoStart;
        RequestsOpen = _songbook.RequestsOpen;
        Pin = _songbook.Pin;
        Port = _songbook.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Urls = IsRunning ? string.Join("\n", _songbook.Urls()) : "";
        ConnectVia = _songbook.PublicLink ? PublicChoice : WifiChoice;
        PublicUrl = _songbook.PublicUrl ?? "";
        PublicStatus = _songbook.PublicStatus;
        PublicConnecting = _songbook.PublicConnecting;
        GuestUrl = _songbook.GuestUrl();
        OnPropertyChanged(nameof(ConnectingText));
        OnPropertyChanged(nameof(ShowPublicStatus));
        _loading = false;
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        Busy = true;
        try
        {
            if (IsRunning)
            {
                await _songbook.StopAsync();
            }
            else
            {
                await _songbook.StartAsync();
                if (_songbook.LastError is { } error)
                {
                    _notifications.ShowError(L.T("songbook.could_not_start"), error);
                }
            }
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand] private void RegeneratePin() => _songbook.RegeneratePin();

    partial void OnPinEnabledChanged(bool value) { if (!_loading) { _songbook.SetPinEnabled(value); } }
    partial void OnAutoStartChanged(bool value) { if (!_loading) { _songbook.SetAutoStart(value); } }
    // ── How guests connect: one at a time ──
    private const string WifiChoice = "Wi-Fi";
    private const string PublicChoice = "Public link";
    public IReadOnlyList<string> ConnectChoices { get; } = [WifiChoice, PublicChoice];
    public bool IsPublic => ConnectVia == PublicChoice;
    public bool IsWifi => !IsPublic;
    public bool PublicWithoutPin => IsPublic && !PinEnabled;

    partial void OnConnectViaChanged(string value)
    {
        OnPropertyChanged(nameof(IsPublic));
        OnPropertyChanged(nameof(IsWifi));
        OnPropertyChanged(nameof(PublicWithoutPin));
        if (!_loading && value is not null)
        {
            _ = SwitchAsync(value == PublicChoice);
        }
    }

    // Running: stops the active way in and starts the other (a few seconds); the Start button waits meanwhile.
    private async Task SwitchAsync(bool toPublic)
    {
        Busy = true;
        try
        {
            await _songbook.SetPublicLinkAsync(toPublic);
        }
        finally
        {
            Busy = false;
        }
    }

    partial void OnRequestsOpenChanged(bool value) { if (!_loading) { _songbook.SetRequestsOpen(value); } }
    partial void OnPortChanged(string value)
    {
        if (!_loading && int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out int port))
        {
            _songbook.SetPort(port);
        }
    }

    public void Dispose() => _songbook.Changed -= OnChanged;
}
