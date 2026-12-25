using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UltrastarDJ.App.Localization;
using UltrastarDJ.App.Library;
using UltrastarDJ.App.ViewModels;

namespace UltrastarDJ.App.Views;

public sealed partial class DjWindow : Window
{
    public DjWindow()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPointerPressedAnywhere, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnKeyDownAnywhere, RoutingStrategies.Tunnel);
        PointerPressed += OnTitleAreaPressed;
        GameLayerHost.PointerMoved += (_, _) => OnGameLayerPointerMoved();
        GameLayerHost.PointerPressed += OnGameLayerPressed;
        _layerIdle.Tick += (_, _) => OnGameLayerIdle();
        AddHandler(KeyUpEvent, OnKeyUpAnywhere, RoutingStrategies.Tunnel);
        // The layer holds the keyboard focus — also after the DJ visited another window: a button behind it (the Game
        // Player's play button) kept it before, and Space released there played again what Space had just paused.
        Activated += (_, _) => FocusGameLayer();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is DjWindowViewModel vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(DjWindowViewModel.GameLayer))
                    {
                        Dispatcher.UIThread.Post(FocusGameLayer);
                    }
                };
            }
        };
    }

    private void FocusGameLayer()
    {
        if (Layer is not null)
        {
            GameLayerHost.Focus();
        }
    }

    // A button reacts to Space when the key comes up: the release must stop where the press was taken — at the game
    // layer, and (Space = preview play / pause) anywhere outside a text field.
    private void OnKeyUpAnywhere(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
        {
            return;
        }

        if ((Layer is not null && e.Key is Key.Space or Key.Escape) || (e.Key == Key.Space && !Typing))
        {
            e.Handled = true;
        }
    }

    // ── Single-screen mode: the game layer over the whole window (DisplayService.GameLayer) ──
    // Its own keys (Space pause / continue, Esc stop → scores, on the scores back, ↑ / ↓ volume) and mouse (the control bar while the mouse moves;
    // pointer hidden when still). Every other key stops here: nothing typed lands in the search field behind it.

    private static readonly Cursor HiddenCursor = new(StandardCursorType.None);
    private readonly DispatcherTimer _layerIdle = new() { Interval = TimeSpan.FromSeconds(3) };

    private BeamerViewModel? Layer => (DataContext as DjWindowViewModel)?.GameLayer;

    private void OnGameLayerPointerMoved()
    {
        if (Layer is not { } layer)
        {
            return;
        }

        layer.BarWanted = true;
        GameLayerHost.Cursor = Cursor.Default;
        _layerIdle.Stop();
        _layerIdle.Start();
    }

    private void OnGameLayerIdle()
    {
        // Not while the DJ is about to click a button on the bar.
        if (GameLayerHost.GetVisualDescendants().OfType<Button>().Any(b => b.IsPointerOver))
        {
            return;
        }

        _layerIdle.Stop();
        if (Layer is { } layer)
        {
            layer.BarWanted = false;
            GameLayerHost.Cursor = layer.IsScore ? Cursor.Default : HiddenCursor;
        }
    }

    // The score screen: a click anywhere goes back to the DJ view (as Esc, or the timer).
    private void OnGameLayerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Layer is { IsScore: true } layer)
        {
            layer.BackToDjCommand.Execute(null);
        }
    }

    private bool OnGameLayerKey(KeyEventArgs e)
    {
        if (Layer is not { } layer || (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.Space when layer.IsGame:
                layer.TogglePauseCommand.Execute(null);
                break;
            case Key.Escape:
                layer.Escape();
                break;
            case Key.Up or Key.Down when layer.IsGame && DataContext is DjWindowViewModel dj:
                // The song's volume in 5 % steps; the bar comes up so the DJ sees the level.
                dj.NowPlaying.Gain = Math.Clamp(Math.Round(dj.NowPlaying.Gain * 20 + (e.Key == Key.Up ? 1 : -1)) / 20, 0, 1);
                OnGameLayerPointerMoved();
                break;
        }

        return true;
    }

    // ── Title bar: the content reaches the window's top edge (ExtendClientAreaToDecorationsHint) ──
    // macOS draws its three buttons over the sidebar's top (its icons start below the top row, SidebarPad). Windows
    // puts its buttons top right over the preview header; Linux desktops that cannot do it keep their own title bar.

    /// <summary>The strip along the top that moves the window: the search and filter row (TopBarHeight).</summary>
    private const double DragStripHeight = 57;
    // A press on an empty spot of the top row (the bars marked "titlebar", the sidebar's top) drags the window, a
    // double-click maximises or restores it — as the title bar did. Popovers and cards reaching up there are not part
    // of the row. Never from a control: a drop-down opens on the release and lets the press pass, and Windows' move
    // loop swallows that release — the filters turned grey and never opened (macOS only moves once the mouse does).
    private void OnTitleAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsExtendedIntoWindowDecorations || e.GetPosition(this).Y > DragStripHeight || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || !InTitleRow(e.Source as Visual) || OnControl(e.Source as Visual))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            BeginMoveDrag(e);
        }

        e.Handled = true;
    }

    private bool InTitleRow(Visual? source)
        => source?.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, Sidebar) || (v is StyledElement { Classes: var c } && c.Contains("titlebar"))) == true;

    // Something the DJ presses to use it (drop-down, button, search field), between the press and the row.
    private static bool OnControl(Visual? source)
        => source?.GetSelfAndVisualAncestors().OfType<InputElement>().Any(c => c is { Focusable: true, IsEffectivelyEnabled: true }) == true;

    // Esc closes the Details popup before anything else sees the key.
    private void OnKeyDownAnywhere(object? sender, KeyEventArgs e)
    {
        if (OnGameLayerKey(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && DataContext is DjWindowViewModel { ShortcutsOpen: true } help)
        {
            help.ShortcutsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is DjWindowViewModel { BlacklistedToLoad: not null } blacklisted)
        {
            blacklisted.CancelBlacklisted();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is DjWindowViewModel { DuetSingers: not null } duet)
        {
            duet.CloseDuetSingers(ok: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is DjWindowViewModel { SongDetails: not null } vm)
        {
            vm.SongDetails = null;
            e.Handled = true;
        }
        else if (OnShortcut(e))
        {
            e.Handled = true;
        }
    }

    // ── Keyboard shortcuts (docs/04-ui.md "Keyboard shortcuts"; the list for the overview: ShortcutList) ──
    // The game takes the command key (⌘ / Ctrl) — nothing starts or stops it by accident while the DJ types or browses;
    // those work while typing too. Single keys (and Space) only when no text field has the focus and no drop-down is
    // open: there they are letters (an open drop-down jumps to the entry starting with the letter). One rule for the
    // whole window — the search, the filters, and every text box / drop-down in the panels, popovers and Details.

    private bool Typing => FocusManager?.GetFocusedElement() switch
    {
        TextBox => true,
        ComboBox box => box.IsDropDownOpen,
        ComboBoxItem => true,
        _ => false,
    };

    private bool OnShortcut(KeyEventArgs e)
    {
        if (DataContext is not DjWindowViewModel vm)
        {
            return false;
        }

        if (Shortcuts.IsCommand(e.KeyModifiers))
        {
            return OnCommandKey(vm, e);
        }

        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control | KeyModifiers.Alt)) != 0 || Typing)
        {
            return false;
        }

        // By the character first: "?" (and on many layouts "/") is typed with Shift — the preview's Shift keys come after.
        switch (e.KeySymbol)
        {
            case "/":
                FocusSearch(vm);
                return true;
            case "?":
                vm.ShortcutsOpen = true;
                return true;
        }

        if (e.KeyModifiers == KeyModifiers.Shift)
        {
            return OnPreviewKey(vm.Preview, e.Key);
        }

        LibraryRow? song = vm.Library.Selected;
        switch (e.Key)
        {
            // The chosen song into the preview player, from wherever the focus is (not only the list itself).
            case Key.Enter when song is not null && FocusManager?.GetFocusedElement() is not Button:
                _ = vm.Library.PreviewSelectedAsync();
                return true;
            case Key.Space:
                Run(vm.Preview.TogglePlayCommand);
                return true;
            case Key.L when song is not null:
                Run(vm.Library.LoadIntoGameCommand, song);
                return true;
            case Key.G:
                Run(vm.ToggleNowPlayingCommand);
                return true;
            case Key.Q when song is not null:
                Run(vm.Library.AddToQueueCommand, song);
                return true;
            case Key.I when song is not null:
                Run(vm.Library.ShowDetailsCommand, song);
                return true;
            case Key.H when song is not null:
                Run(vm.Library.ToggleFavouriteCommand, song);
                return true;
            case Key.Escape when vm.PanelContent is not null:
                vm.ClosePanelCommand.Execute(null);
                return true;
        }

        return PanelOf(e.Key) is { } panel && OpenPanel(vm, panel);
    }

    private bool OnCommandKey(DjWindowViewModel vm, KeyEventArgs e)
    {
        // Which key the system reported with ⌘ / Ctrl — macOS turns some combinations into others (⌘. is "cancel").
        Serilog.Log.Debug("Shortcut: command + {Key} ({Symbol})", e.Key, e.KeySymbol);
        NowPlayingViewModel game = vm.NowPlaying;
        switch (e.Key)
        {
            // ⇧⌘X / Ctrl+Shift+X: clear the search and all filters — also while typing in the search or with a
            // drop-down open. Not ⌘X / Ctrl+X: that is Cut.
            case Key.X when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                Run(vm.Library.ClearFiltersCommand);
                return true;
            case Key.F:
                FocusSearch(vm);
                return true;
            case Key.P:
                Run(game.PlayPauseCommand);
                return true;
            // ⌘E (End). Not ⌘.: macOS keeps that as its "cancel" command — the app never sees it.
            case Key.E:
                Run(game.StopCommand);
                return true;
            case Key.Up or Key.Down:
                game.Gain = Math.Clamp(Math.Round(game.Gain * 20 + (e.Key == Key.Up ? 1 : -1)) / 20, 0, 1);
                return true;
            case Key.S:
                Run(game.HomeCommand);
                return true;
            case Key.G:
                Run(game.PreviewCommand);
                return true;
        }

        return false;
    }

    // Shift + key: the preview player's song (as its buttons) and its volume.
    private static bool OnPreviewKey(PreviewViewModel preview, Key key)
    {
        switch (key)
        {
            case Key.Up or Key.Down:
                preview.Gain = Math.Clamp(Math.Round(preview.Gain * 20 + (key == Key.Up ? 1 : -1)) / 20, 0, 1);
                return true;
            case Key.Q:
                Run(preview.AddToQueueCommand);
                return true;
            case Key.L:
                Run(preview.LoadIntoGameCommand);
                return true;
            default:
                return false;
        }
    }

    // "/" and ⌘F: what lies over the library goes (panel, Details, duet pick, overviews) so the search is free to type
    // in and its results visible. The Game Player card stays — it is not in the way of the search.
    private void FocusSearch(DjWindowViewModel vm)
    {
        vm.ShortcutsOpen = false;
        vm.SingleScreenInfoOpen = false;
        vm.SongDetails = null;
        if (vm.DuetSingers is not null)
        {
            vm.CloseDuetSingers(ok: false);
        }

        if (vm.PanelContent is not null)
        {
            vm.ClosePanelCommand.Execute(null);
        }

        this.FindDescendantOfType<LibraryView>()?.FocusSearch();
    }

    // 1 – 6 the sidebar panels in their order, 7 Settings.
    private static SidebarPanel? PanelOf(Key key) => key switch
    {
        Key.D1 or Key.NumPad1 => SidebarPanel.Layout,
        Key.D2 or Key.NumPad2 => SidebarPanel.Sources,
        Key.D3 or Key.NumPad3 => SidebarPanel.AudioOutput,
        Key.D4 or Key.NumPad4 => SidebarPanel.AudioInput,
        Key.D5 or Key.NumPad5 => SidebarPanel.Displays,
        Key.D6 or Key.NumPad6 => SidebarPanel.Songbook,
        Key.D7 or Key.NumPad7 => SidebarPanel.Settings,
        _ => null,
    };

    private static bool OpenPanel(DjWindowViewModel vm, SidebarPanel panel)
    {
        // As the sidebar: the audio and display panels are locked while a song runs.
        if (vm.AudioLocked && panel is SidebarPanel.AudioOutput or SidebarPanel.AudioInput or SidebarPanel.Displays)
        {
            return true;
        }

        vm.TogglePanelCommand.Execute(panel);
        return true;
    }

    private static void Run(System.Windows.Input.ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }

    // The duet pick: a press on the dimmed area keeps the current pick (the first two set up, or the last choice).
    private void OnDuetBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, DuetLayer) && DataContext is DjWindowViewModel vm)
        {
            vm.CloseDuetSingers(ok: false);
        }
    }

    private void OnBlacklistBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, BlacklistLayer) && DataContext is DjWindowViewModel vm)
        {
            vm.CancelBlacklisted();
        }
    }

    private void OnShortcutsBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, ShortcutsLayer) && DataContext is DjWindowViewModel vm)
        {
            vm.ShortcutsOpen = false;
        }
    }

    // The single-screen explanation closes on a press on its dimmed backdrop.
    private void OnSingleScreenInfoBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, SingleScreenInfoLayer) && DataContext is DjWindowViewModel vm)
        {
            vm.SingleScreenInfoOpen = false;
        }
    }

    // Only a press on the dimmed backdrop itself closes; presses inside the popup bubble up with another source.
    private void OnDetailsBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, DetailsLayer) && DataContext is DjWindowViewModel vm)
        {
            vm.SongDetails = null;
        }
    }

    /// <summary>
    /// Light dismiss for the sidebar popover. Sidebar buttons are excluded so they keep toggling/switching
    /// panels themselves; the empty sidebar area closes like anywhere else. Presses in a drop-down or menu opened from
    /// the panel count as inside. The press is not consumed: clicking a song row closes the panel and selects the row.
    /// The Now Playing card is not a popover and stays open until its own close button.
    /// </summary>
    private void OnPointerPressedAnywhere(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not DjWindowViewModel { PanelContent: not null } vm || e.Source is not Visual source)
        {
            return;
        }

        List<Visual> path = source.GetSelfAndVisualAncestors().ToList();
        // The single-screen explanation sits over the panel it was opened from: a press on it, or outside it, is its
        // own (OnSingleScreenInfoBackdropPressed) — the panel stays open behind it.
        if (path.Any(v => ReferenceEquals(v, SingleScreenInfoLayer) || ReferenceEquals(v, ShortcutsLayer)))
        {
            return;
        }

        // A press in a drop-down list or menu is never "outside": it is a pick (or a scroll) in what the panel opened.
        // Such lists live in a popup (their own window, or the overlay layer) — no need to trace them back to the panel.
        if (path.Any(v => v is PopupRoot or OverlayPopupHost) || !ReferenceEquals(TopLevel.GetTopLevel(source), this))
        {
            return;
        }

        // While a drop-down list is open, Avalonia lays an invisible layer over the whole window: the next press lands
        // there (not on what is under the pointer) and only closes the list. It must not close the panel too — the
        // pointer may well be over the panel (log: "LightDismissOverlayLayer < VisualLayerManager < Panel < DjWindow").
        // (The layer type is internal to Avalonia: matched by name.)
        if (path.Any(v => v.GetType().Name == "LightDismissOverlayLayer"))
        {
            return;
        }

        // Template parts have no logical parent, so walk the logical chain from every element on the visual path.
        bool inPopover = path.Any(v => ReferenceEquals(v, Popover))
            || path.OfType<ILogical>().Any(l => l.GetSelfAndLogicalAncestors().Any(a => ReferenceEquals(a, Popover)));
        bool onSidebarButton = path.OfType<Button>().Any() && path.Any(v => ReferenceEquals(v, Sidebar));
        if (!inPopover && !onSidebarButton)
        {
            vm.CloseOnOutsidePress(string.Join(" < ", path.Take(4).Select(v => v.GetType().Name)));
        }
    }

    // Clipboard and file manager are view concerns: the bug dialog's two extra buttons live here.
    private async void OnCopyDialogDetails(object? sender, RoutedEventArgs e)
    {
        // Title and reasons first, so a pasted report reads on its own.
        if (DataContext is DjWindowViewModel { Dialog: { Details: { } details } dialog } && Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync($"{dialog.Title}\n{string.Join("\n", dialog.Reasons)}\n\n{details}");
        }
    }

    private async void OnOpenLogFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DjWindowViewModel vm)
        {
            await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(vm.LogsFolder));
        }
    }
}
