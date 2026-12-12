using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using UltrastarDJ.App.Services;
using UltrastarDJ.Core.Abstractions;
using UltrastarDJ.Core.Songs;
using UltrastarDJ.Infrastructure.Library;
using UltrastarDJ.App.Localization;

namespace UltrastarDJ.App.ViewModels;

/// <summary>Song Sources panel: local folders and the USDB account.</summary>
public sealed partial class SourcesPanelViewModel : ViewModelBase, IDisposable
{
    private readonly LibraryService _library;
    private readonly UsdbService _usdb;
    private readonly NotificationService _notifications;
    private readonly ILogger<SourcesPanelViewModel> _log;

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";

    [ObservableProperty] private string _usdbUser = "";
    [ObservableProperty] private string _usdbPassword = "";
    [ObservableProperty] private bool _usdbConnected;
    [ObservableProperty] private bool _usdbSyncing;
    [ObservableProperty] private bool _usdbBusy;
    [ObservableProperty] private string _usdbStatus = "";
    [ObservableProperty] private int _usdbCount;
    /// <summary>The USDB switch (same idea as a folder's): off hides its songs, the login stays.</summary>
    [ObservableProperty] private bool _usdbEnabled;

    public SourcesPanelViewModel(LibraryService library, UsdbService usdb, UsdbTextStore texts, UsdbTextDownloader downloader,
        NotificationService notifications, ILogger<SourcesPanelViewModel> log)
    {
        _texts = texts;
        _downloader = downloader;
        _textsMode = texts.Mode;
        texts.Changed += OnTextsChanged;
        downloader.Changed += OnTextsChanged;
        _library = library;
        _usdb = usdb;
        _notifications = notifications;
        _log = log;
        _usdbUser = usdb.Username ?? "";
        _usdbEnabled = library.UsdbEnabled;
        Refresh();
        RefreshUsdb();
        _library.Changed += OnLibraryChanged;
        // A drive plugged in or pulled: the row's "Not connected" follows within the 5 s poll.
        _library.AvailabilityChanged += OnLibraryChanged;
        _usdb.Changed += OnUsdbChanged;
    }

    private readonly UsdbTextStore _texts;
    private readonly UsdbTextDownloader _downloader;

    // ── Song texts kept on this computer (UsdbTextStore / UsdbTextDownloader) ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextsLoaded), nameof(TextsFavourites), nameof(TextsAll))]
    private UsdbTextsMode _textsMode;
    [ObservableProperty] private bool _textsMoving;

    public bool TextsLoaded { get => TextsMode == UsdbTextsMode.Loaded; set => PickTextsMode(value, UsdbTextsMode.Loaded); }
    public bool TextsFavourites { get => TextsMode == UsdbTextsMode.Favourites; set => PickTextsMode(value, UsdbTextsMode.Favourites); }
    public bool TextsAll { get => TextsMode == UsdbTextsMode.All; set => PickTextsMode(value, UsdbTextsMode.All); }

    // Radio buttons: the one switched on sets the mode; the others switching off do nothing.
    private void PickTextsMode(bool on, UsdbTextsMode mode)
    {
        if (on)
        {
            TextsMode = mode;
        }
    }

    partial void OnTextsModeChanged(UsdbTextsMode value)
    {
        if (value != _texts.Mode)
        {
            _texts.SetMode(value);
        }
    }

    public string TextsFolder => _texts.Folder;
    public bool TextsPaused => _texts.Paused;
    public bool TextsCanPause => TextsMode != UsdbTextsMode.Loaded && !_downloader.IsComplete;
    public string TextsProgress
    {
        get
        {
            int onDisk = _texts.Count;
            if (TextsMode == UsdbTextsMode.Loaded || _downloader.Target == 0)
            {
                return L.F("sources.texts_on_disk", onDisk);
            }

            if (_downloader.IsComplete)
            {
                return $"All {_downloader.Target:N0} {(TextsMode == UsdbTextsMode.All ? "song texts" : "favourites")} on this computer ✓";
            }

            string state = _downloader.IsActive ? L.F("sources.time_left", Hours(_downloader.Remaining)) : _texts.Paused ? L.T("sources.paused") : L.T("sources.waiting_usdb");
            return L.F("sources.texts_progress", _downloader.Done, _downloader.Target, _downloader.PercentText, state);
        }
    }

    private static string Hours(TimeSpan t) => LibraryViewModel.Hours(t);

    private void OnTextsChanged() => Dispatcher.UIThread.Post(() =>
    {
        TextsMode = _texts.Mode;
        OnPropertyChanged(nameof(TextsFolder));
        OnPropertyChanged(nameof(TextsPaused));
        OnPropertyChanged(nameof(TextsCanPause));
        OnPropertyChanged(nameof(TextsProgress));
    });

    [RelayCommand] private void ToggleTextsPaused() => _texts.SetPaused(!_texts.Paused);

    [RelayCommand]
    private void ShowTextsFolder()
    {
        try
        {
            Directory.CreateDirectory(_texts.Folder);
            FileReveal.OpenFolder(_texts.Folder);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            UsdbStatus = L.F("sources.open_failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ChangeTextsFolderAsync()
    {
        if (Owner is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> picked = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("sources.texts_folder_title"), AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            await MoveTextsAsync(path);
        }
    }

    [RelayCommand] private Task DefaultTextsFolderAsync() => MoveTextsAsync(null);

    public bool TextsCustomFolder => !_texts.IsDefaultFolder;

    private async Task MoveTextsAsync(string? folder)
    {
        TextsMoving = true;
        try
        {
            int moved = await Task.Run(() => _texts.MoveTo(folder));
            _notifications.Success(L.T("sources.texts_moved"), L.F("sources.texts_moved_detail", moved, _texts.Folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogError(ex, "Moving the song texts failed");
            _notifications.ShowError(L.T("sources.texts_move_failed"), ex.Message);
        }
        finally
        {
            TextsMoving = false;
            OnPropertyChanged(nameof(TextsCustomFolder));
            OnTextsChanged();
        }
    }

    private void OnLibraryChanged() => Dispatcher.UIThread.Post(Refresh);
    private void OnUsdbChanged() => Dispatcher.UIThread.Post(RefreshUsdb);

    public ObservableCollection<SourceRowViewModel> Sources { get; } = [];

    /// <summary>Set by the view: the window used to open the native folder picker.</summary>
    public TopLevel? Owner { get; set; }

    private void Refresh()
    {
        Sources.Clear();
        foreach (SongSource s in _library.Sources)
        {
            SourceRowViewModel row = new(s, _library.CountFor(s.Id), _library.IsAvailable(s.Id), this);
            if (s.Path is { } path && _scans.TryGetValue(Key(path), out ScanState? scan))
            {
                row.Show(scan);
            }

            Sources.Add(row);
        }
    }

    private void RefreshUsdb()
    {
        UsdbConnected = _usdb.IsConnected;
        UsdbSyncing = _usdb.IsSyncing;
        UsdbStatus = _usdb.Status;
        UsdbCount = _usdb.CatalogCount;
        UsdbConnectCommand.NotifyCanExecuteChanged();
        UsdbSyncCommand.NotifyCanExecuteChanged();
    }

    public bool CanConnectUsdb => !UsdbBusy && !UsdbConnected && UsdbUser.Trim().Length > 0 && UsdbPassword.Length > 0;
    partial void OnUsdbUserChanged(string value) => UsdbConnectCommand.NotifyCanExecuteChanged();
    partial void OnUsdbPasswordChanged(string value) => UsdbConnectCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanConnectUsdb))]
    private async Task UsdbConnectAsync()
    {
        UsdbBusy = true;
        try
        {
            if (await _usdb.ConnectAsync(UsdbUser.Trim(), UsdbPassword))
            {
                UsdbPassword = "";
            }
        }
        catch (UsdbException ex)
        {
            _log.LogWarning("USDB connect failed: {Error}", ex.Message);
            UsdbStatus = ex.Message;
        }
        finally
        {
            UsdbBusy = false;
            RefreshUsdb();
        }
    }

    private bool CanSyncUsdb() => UsdbConnected && !UsdbSyncing;

    [RelayCommand(CanExecute = nameof(CanSyncUsdb))]
    private Task UsdbSyncAsync() => _usdb.SyncAsync(full: false);

    [RelayCommand(CanExecute = nameof(CanSyncUsdb))]
    private Task UsdbFullSyncAsync() => _usdb.SyncAsync(full: true);

    [RelayCommand] private void UsdbAbort() => _usdb.AbortSync();

    // Disconnecting asks first, in the card: getting the songs back means logging in and downloading the song list
    // again (minutes). Marks survive (USDB song ids are stable), and so do the song texts on disk.
    [ObservableProperty] private bool _usdbConfirmingDisconnect;

    [RelayCommand] private void UsdbAskDisconnect() => UsdbConfirmingDisconnect = true;
    [RelayCommand] private void UsdbCancelDisconnect() => UsdbConfirmingDisconnect = false;

    [RelayCommand]
    private void UsdbDisconnect()
    {
        UsdbConfirmingDisconnect = false;
        _usdb.Disconnect();
        UsdbPassword = "";
        RefreshUsdb();
    }

    public void Dispose()
    {
        _library.Changed -= OnLibraryChanged;
        _library.AvailabilityChanged -= OnLibraryChanged;
        _usdb.Changed -= OnUsdbChanged;
        _texts.Changed -= OnTextsChanged;
        _downloader.Changed -= OnTextsChanged;
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (Owner is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> picked = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("sources.add_folder_title"), AllowMultiple = false });
        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is null)
        {
            return;
        }

        if (_library.Sources.Any(s => s.Path is { } p && Key(p) == Key(path)))
        {
            return;
        }

        await RunScanAsync(path, added: true, () => _library.AddLocalFolderAsync(path, Progress(path)));
    }

    public Task RescanAsync(string sourceId)
        => _library.Sources.FirstOrDefault(s => s.Id == sourceId)?.Path is { } path
            ? RunScanAsync(path, added: false, () => _library.RescanAsync(sourceId, Progress(path)))
            : Task.CompletedTask;

    public void Remove(string sourceId) => _library.RemoveSource(sourceId);

    public void ShowFolder(string folder)
    {
        try
        {
            FileReveal.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Status = L.F("sources.open_failed", ex.Message);
        }
    }

    public void SetEnabled(string sourceId, bool enabled) => _library.SetEnabled(sourceId, enabled);

    partial void OnUsdbEnabledChanged(bool value) => _library.SetUsdbEnabled(value);

    // ── Scan feedback in the folder's card ──
    // While a folder scans its card shows a spinner and the progress; afterwards what changed ("✓ 3 new songs") for a
    // few seconds — a rescan can take one second, and a line under all cards said nothing about which folder or what
    // changed. Kept here by folder path, not in the card: the cards are rebuilt whenever the library changes, and the
    // panel (a singleton) keeps it while closed, so a scan still shows when it is opened again.

    /// <summary>What a folder's card shows about its scan: running (with the progress) or the result.</summary>
    public sealed record ScanState(bool Scanning, string Text);

    private static readonly TimeSpan ScanResultShown = TimeSpan.FromSeconds(5);
    private readonly Dictionary<string, ScanState> _scans = [];
    private readonly Dictionary<string, int> _scanRuns = [];

    private static string Key(string path) => Path.GetFullPath(path);

    private void SetScan(string path, ScanState? scan)
    {
        string key = Key(path);
        if (scan is null)
        {
            _scans.Remove(key);
        }
        else
        {
            _scans[key] = scan;
        }

        foreach (SourceRowViewModel row in Sources.Where(r => r.Path.Length > 0 && Key(r.Path) == key))
        {
            row.Show(scan);
        }
    }

    private Progress<LocalFolderScanner.Progress> Progress(string path)
        => new(p => SetScan(path, new ScanState(true, L.F("sources.scanning", p.Parsed, p.Found))));

    private async Task RunScanAsync(string path, bool added, Func<Task<LibraryService.ScanSummary?>> scan)
    {
        string key = Key(path);
        int run = _scanRuns[key] = _scanRuns.GetValueOrDefault(key) + 1;
        Busy = true;
        SetScan(path, new ScanState(true, L.T("sources.scan_starting")));
        try
        {
            LibraryService.ScanSummary? summary = await scan();
            SetScan(path, summary is null ? null : new ScanState(false, ScanResult(summary, added)));
            await Task.Delay(ScanResultShown);
            if (_scanRuns[key] == run)
            {
                SetScan(path, null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogError(ex, "Scan failed");
            SetScan(path, null);
            _notifications.ShowError(L.T("sources.scan_failed"), ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    // "✓ 3 new songs · 1 song updated · 2 songs removed", "✓ Up to date"; a new folder: "✓ 3400 songs found".
    private static string ScanResult(LibraryService.ScanSummary s, bool added)
    {
        if (added)
        {
            return s.Added == 1 ? L.T("sources.scan_found_one") : L.F("sources.scan_found", s.Added);
        }

        List<string> parts = [];
        if (s.Added > 0)
        {
            parts.Add(s.Added == 1 ? L.T("sources.scan_new_one") : L.F("sources.scan_new", s.Added));
        }

        if (s.Updated > 0)
        {
            parts.Add(s.Updated == 1 ? L.T("sources.scan_updated_one") : L.F("sources.scan_updated", s.Updated));
        }

        if (s.Removed > 0)
        {
            parts.Add(s.Removed == 1 ? L.T("sources.scan_removed_one") : L.F("sources.scan_removed", s.Removed));
        }

        return parts.Count == 0 ? L.T("sources.scan_up_to_date") : "✓ " + string.Join(" · ", parts);
    }
}

public sealed partial class SourceRowViewModel(SongSource source, int count, bool available, SourcesPanelViewModel owner) : ObservableObject
{
    /// <summary>Switched off: its songs leave the library and the source filter (prototype's toggle).</summary>
    [ObservableProperty] private bool _enabled = source.Enabled;

    public string Label => source.Label;
    public string Path => source.Path ?? "";
    /// <summary>Folder unreachable (USB drive pulled). Only for enabled sources — a switched-off one is not checked.</summary>
    public bool IsMissing => source.Enabled && !available;
    public string CountText => IsMissing ? L.T("sources.not_connected") : L.F("sources.n_songs", count);

    /// <summary>Scanning now (spinner instead of the rescan arrow).</summary>
    [ObservableProperty] private bool _scanning;
    /// <summary>Scan progress or result, shown instead of the song count; empty = the count.</summary>
    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private bool _scanDone;

    public bool ShowsCount => ScanText.Length == 0;

    partial void OnScanTextChanged(string value) => OnPropertyChanged(nameof(ShowsCount));

    public void Show(SourcesPanelViewModel.ScanState? scan)
    {
        Scanning = scan?.Scanning ?? false;
        ScanDone = scan is { Scanning: false };
        ScanText = scan?.Text ?? "";
    }
    public double Opacity => IsMissing || !source.Enabled ? 0.5 : 1.0;

    partial void OnEnabledChanged(bool value) => owner.SetEnabled(source.Id, value);

    [RelayCommand] private Task RescanAsync() => owner.RescanAsync(source.Id);
    // Removing asks first, in the card: a song's id contains its folder's id, and a folder added again gets a new one —
    // its songs' favourites, broken / blacklist marks and notes would no longer find them, nor saved queues or requests.
    [ObservableProperty] private bool _confirmingRemove;

    [RelayCommand] private void AskRemove() => ConfirmingRemove = true;
    [RelayCommand] private void CancelRemove() => ConfirmingRemove = false;
    [RelayCommand] private void Remove() => owner.Remove(source.Id);
    [RelayCommand] private void ShowFolder() => owner.ShowFolder(Path);
}
