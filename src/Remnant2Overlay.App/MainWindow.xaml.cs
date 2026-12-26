using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Remnant2Overlay.Icons;

namespace Remnant2Overlay.App;

public partial class MainWindow : Window
{
    private const int HotkeyId = 0x5232;
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x2, ModShift = 0x4, VkO = 0x4F;

    private readonly Settings _settings = Settings.Load();
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _reloadDebounce = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer _saveCheck = new() { Interval = TimeSpan.FromMinutes(1) };
    private FileSystemWatcher? _watcher;

    // Phone sync: upload a few seconds after a change settles, and check for the phone's changes every minute.
    private readonly PhoneSync _phoneSync = new();
    private readonly DispatcherTimer _syncDebounce = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _syncPoll = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool _syncing, _syncAgain;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(_settings);
        DataContext = _vm;

        Width = _settings.Width;
        Height = _settings.Height;
        if (_settings.Left is { } left && _settings.Top is { } top)
        {
            Left = left;
            Top = top;
        }

        _reloadDebounce.Tick += (_, _) =>
        {
            _reloadDebounce.Stop();
            _vm.LoadSave(_settings.ProfilePath);
        };

        _saveCheck.Tick += (_, _) => _vm.ReloadIfOutdated();
        _saveCheck.Start();

        _syncDebounce.Tick += (_, _) =>
        {
            _syncDebounce.Stop();
            _ = SyncPhoneAsync();
        };
        _syncPoll.Tick += (_, _) => _ = SyncPhoneAsync();
        _vm.SyncNeeded += () =>
        {
            if (!_phoneSync.SignedIn) return;
            _syncDebounce.Stop();
            _syncDebounce.Start();
        };

        // The window shows first, so it's there even if reading the save is slow or fails.
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _vm.LoadSave(null);
            WatchSave();
            // Fill in any icons missing from the local cache; runs in the background.
            _ = _vm.SyncIconsAsync();
            // Automatic once set up: the first start opens the browser to sign in, later starts reuse the saved token.
            if (PhoneSync.HasClientFile && !_settings.PhoneSyncOff) _ = StartPhoneSyncAsync();
        });
    }

    private async Task StartPhoneSyncAsync()
    {
        if (!PhoneSync.HasClientFile)
        {
            _vm.SyncStatus = $"Phone sync: Google client file missing ({PhoneSync.ClientFile}). See README.";
            PhoneSyncToggle.IsChecked = false;
            return;
        }

        try
        {
            // Google accepts a saved sign-in without checking it, so an expired one only shows at the first sync. That
            // sync forgets it, and the second round opens the browser to sign in again.
            for (int round = 0; round < 2 && !_phoneSync.SignedIn; round++)
            {
                _vm.SyncStatus = "Phone sync: signing in with Google (check your browser)…";
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                await _phoneSync.SignInAsync(timeout.Token);
                _settings.PhoneSyncOff = false;
                PhoneSyncToggle.IsChecked = true;
                _syncPoll.Start();
                await SyncPhoneAsync();
            }
        }
        catch (Exception e)
        {
            _vm.SyncStatus = $"Phone sync: sign-in failed ({e.Message})";
            PhoneSyncToggle.IsChecked = false;
        }
    }

    private async Task SyncPhoneAsync()
    {
        if (!_phoneSync.SignedIn) return;
        // One round trip at a time; a change during a sync gets its own pass afterwards.
        if (_syncing)
        {
            _syncAgain = true;
            return;
        }

        _syncing = true;
        try
        {
            do
            {
                _syncAgain = false;
                var merged = await _phoneSync.SyncAsync(_vm.BuildSyncDocument());
                _vm.ApplySynced(merged);
                _vm.SyncStatus = $"Phone sync: up to date at {DateTime.Now:t}";
            } while (_syncAgain);
        }
        catch (Remnant2Overlay.Sync.DriveSyncException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            // Nothing reaches the phone until the user signs in again, so turn the button off to show it.
            _syncPoll.Stop();
            _syncDebounce.Stop();
            await _phoneSync.SignOutAsync();
            PhoneSyncToggle.IsChecked = false;
            _vm.SyncStatus = "Phone sync STOPPED: your Google sign-in ran out. Click Phone sync to sign in again.";
        }
        catch (Remnant2Overlay.Sync.DriveSyncException e) when (e.NeedsSignIn)
        {
            _vm.SyncStatus = "Phone sync: Google sign-in expired or was revoked. Turn Phone sync off and on to sign in again.";
        }
        catch (Exception e)
        {
            // Offline or Drive hiccup: the next change or the minute timer tries again.
            _vm.SyncStatus = $"Phone sync failed at {DateTime.Now:t}: {e.Message}";
        }
        finally
        {
            _syncing = false;
        }
    }

    private async void PhoneSync_Click(object sender, RoutedEventArgs e)
    {
        if (PhoneSyncToggle.IsChecked == true)
        {
            if (!PhoneSync.HasClientFile)
            {
                PhoneSyncToggle.IsChecked = false;
                MessageBox.Show(this,
                    "Phone sync needs a Google OAuth client for this PC.\n\n" +
                    $"Download the Desktop app client JSON from Google Cloud Console and save it as:\n{PhoneSync.ClientFile}\n\n" +
                    "The README's \"Phone sync\" section has the steps.",
                    "Remnant 2 Overlay", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            await StartPhoneSyncAsync();
        }
        else
        {
            _syncPoll.Stop();
            _syncDebounce.Stop();
            _settings.PhoneSyncOff = true;
            await _phoneSync.SignOutAsync();
            _vm.SyncStatus = "Phone sync off. Your data stays in Google Drive for the phone app.";
        }
    }

    // The game rewrites the saves on checkpoints; reload shortly after they settle.
    private void WatchSave()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (_settings.ProfilePath is not { } path || !File.Exists(path)) return;

        // Watch profile.sav and save_N.sav: the world save changes when you roll or progress a run.
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, "*.sav")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        void SaveWritten(object sender, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
        {
            _reloadDebounce.Stop();
            _reloadDebounce.Start();
        });
        // A save can also be replaced by a new file instead of written in place.
        _watcher.Changed += SaveWritten;
        _watcher.Created += SaveWritten;
        _watcher.Renamed += SaveWritten;
        _watcher.EnableRaisingEvents = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)!.AddHook(WndProc);
        RegisterHotKey(handle, HotkeyId, ModControl | ModShift, VkO);

        MoveOnScreen();
        if (_settings.Maximized) WindowState = WindowState.Maximized;
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
    }

    private void DisplaysChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(MoveOnScreen);

    /// <summary>Moves the window to the main screen if its title bar isn't on any connected one, e.g. because it was
    /// last used on a monitor that's off or unplugged.</summary>
    private void MoveOnScreen()
    {
        // Windows keeps a minimized window far outside every screen; it's checked when it's restored.
        if (WindowState == WindowState.Minimized || !GetWindowRect(new WindowInteropHelper(this).Handle, out var rect)) return;
        var title = new NativePoint { X = (rect.Left + rect.Right) / 2, Y = rect.Top + 15 };
        if (MonitorFromPoint(title, MonitorDefaultToNull) != IntPtr.Zero) return;

        WindowState = WindowState.Normal;
        var screen = SystemParameters.WorkArea;
        Width = Math.Min(Width, screen.Width);
        Height = Math.Min(Height, screen.Height);
        Left = screen.Left + (screen.Width - Width) / 2;
        Top = screen.Top + (screen.Height - Height) / 2;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // After Windows has put the window back in place.
        if (WindowState != WindowState.Minimized) Dispatcher.BeginInvoke(MoveOnScreen);
    }

    /// <summary>Restores the window if it's minimized, and puts it in front.</summary>
    public void BringUp()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        MoveOnScreen();
        Activate();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            // Minimized instead of hidden, so it always stays in the taskbar.
            if (WindowState != WindowState.Minimized) SystemCommands.MinimizeWindow(this);
            else BringUp();
            handled = true;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // The normal position and size, also while the window is minimized or maximized.
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Width = Width;
        _settings.Height = Height;
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.Save();
        SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        _vm.CancelIconSync();
        _watcher?.Dispose();
        _saveCheck.Stop();
        _syncPoll.Stop();
        _syncDebounce.Stop();
        base.OnClosing(e);
    }

    private void Tile_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ItemTileViewModel tile }) return;
        // Manual mode: click marks owned/missing. Otherwise click opens the item's details.
        if (_vm.ManualMode) _vm.Toggle(tile);
        else _vm.ShowDetails(tile);
    }

    private void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ItemTileViewModel tile }) _vm.ShowDetails(tile);
    }

    private void RunTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is RunNode { ItemId: { } id }) _vm.ShowDetails(id);
    }

    private void PlanItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlanItemView { ItemId: { } id } }) _vm.ShowDetails(id);
    }

    private void ShowPlan_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MapBox box }) return;
        _vm.ShowPlan(box.Location);
        AreaMapScroll.ScrollToHome();
    }

    private void MapRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MapRow { ItemId: { } id } }) _vm.ShowDetails(id);
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => _vm.CloseDetails();

    private void OpenSave_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Remnant 2 profile.sav",
            Filter = "Remnant 2 profile|profile.sav|Save files|*.sav",
            InitialDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Remnant2", "Steam"),
        };
        if (dialog.ShowDialog(this) != true) return;
        _vm.LoadSave(dialog.FileName);
        WatchSave();
    }

    private void GameFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select your Remnant 2 install folder" };
        if (dialog.ShowDialog(this) != true) return;
        if (GameLocator.NormalizePaksFolder(dialog.FolderName) is null)
        {
            MessageBox.Show(this, "That folder doesn't contain Remnant 2's .pak files. Pick the Remnant2 folder in steamapps\\common.",
                "Remnant 2 Overlay", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _vm.SetGameFolder(dialog.FolderName);
    }

    private void ReextractIcons_Click(object sender, RoutedEventArgs e) => _ = _vm.SyncIconsAsync(force: true);
    private void Reload_Click(object sender, RoutedEventArgs e) => _vm.LoadSave(_settings.ProfilePath);
    private void ClearManual_Click(object sender, RoutedEventArgs e) => _vm.ClearManual();

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const uint MonitorDefaultToNull = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
}
