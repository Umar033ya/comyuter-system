using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace MatrixKiosk;

public sealed class KioskForm : Form
{
    private const int AdminHotkeyId = 0x1001;
    private const int BackupHotkeyId = 0x1002;
    private const int WmHotkey = 0x0312;
    private const int WmSysCommand = 0x0112;
    private const int ScClose = 0xF060;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwRestore = 9;
    private const string VirtualHostOrigin = "https://kiosk.local/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly WebView2 _webView;
    private readonly KioskConfig _config;
    private readonly KeyboardBlocker _keyboardBlocker;
    private readonly System.Windows.Forms.Timer _hookWatchdog;
    private readonly System.Windows.Forms.Timer _launchWatchdog;
    private readonly ReturnBarForm _returnBar;
    private string _wwwrootPath = "";
    private bool _allowAdminExit;
    private bool _primaryHotkeyRegistered;
    private bool _backupHotkeyRegistered;
    private bool _isGameRunning;
    private bool _gameWindowActive;
    private bool _showingSystemError;
    private DateTime _gameSessionStartedAt;
    private string _pendingGameTitle = "";
    private GameSessionTracker? _gameTracker;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    public KioskForm()
    {
        Text = "GAMING PC #01 • MATRIX ZONE";
        BackColor = Color.FromArgb(2, 6, 23);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;

        var screenBounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        Bounds = screenBounds;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(2, 6, 23)
        };

        _config = KioskConfig.Load();

        _keyboardBlocker = new KeyboardBlocker(
            onAdminExit: () =>
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(TriggerAdminExit);
                }
            });

        _hookWatchdog = new System.Windows.Forms.Timer { Interval = 5000 };
        _hookWatchdog.Tick += OnHookWatchdogTick;

        _launchWatchdog = new System.Windows.Forms.Timer { Interval = 1000 };
        _launchWatchdog.Tick += OnLaunchWatchdogTick;

        _returnBar = new ReturnBarForm(() => ReturnFromGameToKiosk());

        Controls.Add(_webView);
        Load += OnFormLoad;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _hookWatchdog.Stop();
            _hookWatchdog.Tick -= OnHookWatchdogTick;
            _hookWatchdog.Dispose();
            _launchWatchdog.Stop();
            _launchWatchdog.Tick -= OnLaunchWatchdogTick;
            _launchWatchdog.Dispose();
            _gameTracker?.Dispose();
            _gameTracker = null;
            _keyboardBlocker.Dispose();
            _returnBar.Dispose();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyBlockerMode();
        _keyboardBlocker.Install();

        _primaryHotkeyRegistered = RegisterHotKey(
            Handle,
            AdminHotkeyId,
            ModControl | ModShift | ModNoRepeat,
            (uint)Keys.Q);

        _backupHotkeyRegistered = RegisterHotKey(
            Handle,
            BackupHotkeyId,
            ModControl | ModAlt | ModNoRepeat,
            (uint)Keys.F12);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _keyboardBlocker.Uninstall();

        if (_primaryHotkeyRegistered)
        {
            UnregisterHotKey(Handle, AdminHotkeyId);
            _primaryHotkeyRegistered = false;
        }
        if (_backupHotkeyRegistered)
        {
            UnregisterHotKey(Handle, BackupHotkeyId);
            _backupHotkeyRegistered = false;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_config.AutoReinstallHook)
        {
            _hookWatchdog.Start();
        }
        EnforceFullscreenTopMost(activate: true);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // While a game window is actually active the kiosk must stay minimized when it loses
        // activation. During a pending launch (before any game window exists) the kiosk keeps
        // itself fullscreen and topmost so the desktop is never exposed.
        if (!_allowAdminExit && !_gameWindowActive && !_showingSystemError && !IsDisposed && Visible)
        {
            BeginInvoke(() => EnforceFullscreenTopMost(activate: false));
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowAdminExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Shift | Keys.Q) ||
            keyData == (Keys.Control | Keys.Alt | Keys.F12))
        {
            TriggerAdminExit();
            return true;
        }

        if (keyData == (Keys.Alt | Keys.F4) || keyData == (Keys.Alt | Keys.Tab))
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey)
        {
            var id = m.WParam.ToInt32();
            if (id == AdminHotkeyId || id == BackupHotkeyId)
            {
                TriggerAdminExit();
                return;
            }
        }

        if (m.Msg == WmSysCommand && !_allowAdminExit && (m.WParam.ToInt32() & 0xFFF0) == ScClose)
        {
            return;
        }

        base.WndProc(ref m);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed && IsHandleCreated && !(_isGameRunning && _gameWindowActive))
        {
            BeginInvoke(() => EnforceFullscreenTopMost(activate: false));
        }
    }

    private void OnHookWatchdogTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        // Windows can drop low-level hooks (for example after certain session switches).
        // Reinstall it automatically while the kiosk owns the desktop. This watchdog only
        // touches the keyboard hook - it must never restore/activate the kiosk window while
        // a game session is running.
        if (!_keyboardBlocker.IsInstalled)
        {
            ApplyBlockerMode();
            _keyboardBlocker.Install();
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (e.Reason is SessionSwitchReason.SessionUnlock
            or SessionSwitchReason.SessionLogon
            or SessionSwitchReason.ConsoleConnect
            or SessionSwitchReason.RemoteConnect)
        {
            BeginInvoke(() =>
            {
                // Unlock/logon events must not restore the kiosk while the game window is active.
                // During a pending launch (no game window yet) restore the locked fullscreen kiosk.
                if ((_isGameRunning && _gameWindowActive) || IsDisposed || !IsHandleCreated)
                {
                    return;
                }

                ApplyBlockerMode();
                if (!_keyboardBlocker.IsInstalled)
                {
                    _keyboardBlocker.Install();
                }

                EnforceFullscreenTopMost(activate: true);
            });
        }
    }

    private void ApplyBlockerMode()
    {
        if (_isGameRunning && _gameWindowActive)
        {
            // Real game window is on screen: relax key blocking according to kiosk.config.json.
            // Admin exit hotkeys still work because the hook stays installed.
            _keyboardBlocker.BlockTaskSwitching = _config.BlockAltTabDuringGame;
            _keyboardBlocker.BlockAltF4 = _config.BlockAltF4DuringGame;
        }
        else
        {
            // Kiosk owns the screen (including while waiting for a launched game to appear).
            _keyboardBlocker.BlockTaskSwitching = true;
            _keyboardBlocker.BlockAltF4 = true;
        }
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        KioskLog.Write("Kiosk form loading");
        EnforceFullscreenTopMost(activate: true);

        try
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MatrixKiosk",
                "WebView2");

            CoreWebView2EnvironmentOptions? options = null;
            var debugPort = Environment.GetEnvironmentVariable("MATRIX_KIOSK_REMOTE_DEBUG_PORT");
            if (!string.IsNullOrWhiteSpace(debugPort) && int.TryParse(debugPort, out var port) && port is > 0 and < 65536)
            {
                options = new CoreWebView2EnvironmentOptions($"--remote-debugging-port={port}");
                KioskLog.Write($"WebView2 remote debugging enabled on port {port}");
            }

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
            await _webView.EnsureCoreWebView2Async(env);

            ConfigureWebView(_webView.CoreWebView2);
        }
        catch (Exception ex)
        {
            KioskLog.Write($"WebView2 load failed: {ex}");
            _showingSystemError = true;
            MessageBox.Show(
                $"WebView2 yuklanmadi: {ex.Message}\n\nChiqish uchun Ctrl+Shift+Q (yoki Ctrl+Alt+F12) bosing.",
                "Matrix Kiosk Xatosi",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            _showingSystemError = false;
        }
    }

    private void ConfigureWebView(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationCompleted += OnNavigationCompleted;
        core.WebMessageReceived += OnWebMessageReceived;

        _wwwrootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!Directory.Exists(_wwwrootPath))
        {
            _wwwrootPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        }

        Directory.CreateDirectory(GameScanner.IconsCacheDirectory);

        core.SetVirtualHostNameToFolderMapping(
            "kiosk.local",
            _wwwrootPath,
            CoreWebView2HostResourceAccessKind.Allow);

        core.SetVirtualHostNameToFolderMapping(
            "icons.local",
            GameScanner.IconsCacheDirectory,
            CoreWebView2HostResourceAccessKind.Allow);

        KioskLog.Write($"WebView2 configured; wwwroot='{_wwwrootPath}'");
        core.Navigate($"{VirtualHostOrigin}index.html");
    }

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.Uri.StartsWith(VirtualHostOrigin, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
        }
    }

    private static void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess && !(_isGameRunning && _gameWindowActive))
        {
            Activate();
            _webView.Focus();
            _ = SendScannedGamesAsync();
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            switch (typeProp.GetString())
            {
                case "admin_exit":
                    TriggerAdminExit();
                    break;

                case "get_games":
                case "rescan_games":
                    _ = SendScannedGamesAsync();
                    break;

                case "launch_game":
                    HandleGameLaunch(doc.RootElement);
                    break;

                case "cancel_launch":
                    if (_isGameRunning && !_gameWindowActive)
                    {
                        var title = _pendingGameTitle;
                        KioskLog.Write($"Launch cancelled from page: {title}");
                        ReturnFromGameToKiosk(title, "Ishga tushirish bekor qilindi.");
                    }
                    break;

                case "session_locked":
                    // Page lifecycle event must never pull the kiosk back over a running game.
                    if (!_isGameRunning)
                    {
                        ReturnFromGameToKiosk();
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages from page
        }
    }

    private async Task SendScannedGamesAsync()
    {
        try
        {
            var games = await Task.Run(() => GameScanner.ScanAll(_wwwrootPath));
            if (!IsDisposed && _webView.CoreWebView2 is not null)
            {
                PostMessageToWeb(new
                {
                    type = "games_loaded",
                    games
                });
            }
        }
        catch
        {
            // Frontend will fall back to games.json if scan fails
        }
    }

    private void HandleGameLaunch(JsonElement message)
    {
        var gameName = GetStr(message, "game", "O'yin");

        if (_isGameRunning)
        {
            PostMessageToWeb(new
            {
                type = "launch_result",
                ok = false,
                game = gameName,
                message = "Hozir boshqa o'yin jarayoni kuzatilmoqda. Avval uni yoping yoki \"KIOSKGA QAYTISH\" tugmasini bosing."
            });
            return;
        }

        var request = new GameLaunchRequest(
            GameTitle: gameName,
            LaunchType: GetStr(message, "launchType"),
            ExecutablePath: GetStr(message, "executablePath"),
            Arguments: GetStr(message, "arguments"),
            WorkingDirectory: GetStr(message, "workingDirectory"),
            SteamAppId: GetStr(message, "steamAppId"));

        KioskLog.Write(
            $"Launch requested: '{gameName}' type='{request.LaunchType}' exe='{request.ExecutablePath}' steam='{request.SteamAppId}'");

        var result = GameLauncher.Launch(request);
        if (!result.Success)
        {
            KioskLog.Write($"Launch failed: '{gameName}': {result.Message}");
            // Keep the kiosk on top and let the page modal show the exact reason.
            EnforceFullscreenTopMost(activate: true);
            PostMessageToWeb(new
            {
                type = "launch_result",
                ok = false,
                game = gameName,
                launchType = result.LaunchType,
                message = result.Message
            });
            return;
        }

        try
        {
            BeginGameSession(gameName, result);
        }
        catch (Exception ex)
        {
            KioskLog.Write($"BeginGameSession failed: {ex}");
            _launchWatchdog.Stop();
            var failedTracker = _gameTracker;
            _gameTracker = null;
            try { failedTracker?.Dispose(); } catch { }
            result.Process?.Dispose();
            _isGameRunning = false;
            _gameWindowActive = false;
            _pendingGameTitle = "";
            ReturnFromGameToKiosk(gameName, $"O'yin sessiyasi boshlanmadi: {ex.Message}");
            return;
        }

        KioskLog.Write($"Launch started: '{gameName}' ({result.Message})");
        PostMessageToWeb(new
        {
            type = "launch_result",
            ok = true,
            game = gameName,
            launchType = result.LaunchType,
            message = result.Message
        });
        PostMessageToWeb(new
        {
            type = "launch_status",
            game = gameName,
            message = "O'yin oynasi kutilmoqda..."
        });
    }

    private void BeginGameSession(string gameName, GameLaunchResult result)
    {
        // The kiosk stays fullscreen, topmost and locked until the game/launcher window is
        // actually visible. Minimizing immediately (the old behaviour) exposed the Windows
        // desktop while Steam/launchers were still starting and looked like a cancelled launch.
        _isGameRunning = true;
        _gameWindowActive = false;
        _pendingGameTitle = gameName;
        _gameSessionStartedAt = DateTime.UtcNow;
        ApplyBlockerMode();
        EnforceFullscreenTopMost(activate: true);
        if (_config.ShowReturnBarDuringGame)
        {
            ShowReturnBar();
        }
        else if (_returnBar.Visible)
        {
            _returnBar.Hide();
        }

        _launchWatchdog.Stop();
        _launchWatchdog.Start();

        _gameTracker?.Dispose();
        _gameTracker = null;

        var trackedGameName = gameName;
        GameSessionTracker? tracker = null;
        tracker = new GameSessionTracker(
            trackedGameName,
            result.LaunchType,
            result.Process,
            result.MonitorDirectory,
            _config.GameStartupGraceSeconds,
            _config.MinGameRunSeconds,
            _config.GameExitGraceSeconds,
            reason =>
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(() =>
                    {
                        // Ignore callbacks from a stale tracker / an already closed session.
                        if (!IsDisposed && _isGameRunning && ReferenceEquals(_gameTracker, tracker))
                        {
                            ReturnFromGameToKiosk(trackedGameName, reason);
                        }
                    });
                }
            },
            hwnd =>
            {
                KioskLog.Write($"Game window detected for '{trackedGameName}' (hwnd=0x{hwnd.ToInt64():X})");
                if (InvokeRequired)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() => OnGameWindowDetected(tracker, trackedGameName, hwnd));
                    }
                }
                else
                {
                    OnGameWindowDetected(tracker, trackedGameName, hwnd);
                }
            });
        _gameTracker = tracker;
        tracker.Start();
    }

    private void OnGameWindowDetected(GameSessionTracker? tracker, string gameName, IntPtr hwnd)
    {
        if (IsDisposed || !_isGameRunning || _gameWindowActive || !ReferenceEquals(_gameTracker, tracker))
        {
            return;
        }

        // Never step aside without a real window to focus: minimizing with no target would
        // expose the Windows desktop instead of the game.
        if (hwnd == IntPtr.Zero)
        {
            KioskLog.Write($"Game window detected for '{gameName}' without a valid hwnd; keeping kiosk on top");
            return;
        }

        try
        {
            EnterGameMode(hwnd);
            PostMessageToWeb(new
            {
                type = "game_started",
                game = gameName
            });
        }
        catch (Exception ex)
        {
            KioskLog.Write($"EnterGameMode failed: {ex}");
            ReturnFromGameToKiosk(gameName, $"O'yin oynasini ochishda xatolik: {ex.Message}");
        }
    }

    private void OnLaunchWatchdogTick(object? sender, EventArgs e)
    {
        if (!_isGameRunning || _gameWindowActive)
        {
            _launchWatchdog.Stop();
            return;
        }

        var elapsed = (DateTime.UtcNow - _gameSessionStartedAt).TotalSeconds;
        if (elapsed < _config.GameLaunchTimeoutSeconds)
        {
            return;
        }

        _launchWatchdog.Stop();
        var title = string.IsNullOrWhiteSpace(_pendingGameTitle) ? "O'yin" : _pendingGameTitle;
        KioskLog.Write($"Launch timeout after {elapsed:F1}s waiting for a window: '{title}'");
        ReturnFromGameToKiosk(
            title,
            $"{title}: o'yin oynasi {_config.GameLaunchTimeoutSeconds} soniya ichida ochilmadi. Qayta urinib ko'ring.");
    }

    private void EnterGameMode(IntPtr gameWindowHandle)
    {
        if (_gameWindowActive)
        {
            return;
        }

        if (gameWindowHandle == IntPtr.Zero)
        {
            return;
        }

        _gameWindowActive = true;
        _launchWatchdog.Stop();
        ApplyBlockerMode();
        KioskLog.Write($"Entering game mode; minimizing kiosk and focusing hwnd=0x{gameWindowHandle.ToInt64():X}");

        if (_config.ShowReturnBarDuringGame)
        {
            ShowReturnBar();
        }
        else if (_returnBar.Visible)
        {
            _returnBar.Hide();
        }

        // Hand focus to the real game window first, then minimize the kiosk.
        FocusExternalWindow(gameWindowHandle);

        TopMost = false;
        SetWindowPos(Handle, HwndNoTopmost, Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height, SwpNoActivate);
        WindowState = FormWindowState.Minimized;

        // Repeat after minimizing: Windows may otherwise activate the desktop/taskbar instead.
        FocusExternalWindow(gameWindowHandle);
    }

    private static void FocusExternalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (IsIconic(hwnd))
            {
                ShowWindowAsync(hwnd, SwRestore);
            }
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        catch
        {
            // Focus handoff is best-effort.
        }
    }

    private void ShowReturnBar()
    {
        var area = Screen.FromControl(this).Bounds;
        _returnBar.Location = new Point(area.Right - _returnBar.Width - 18, area.Top + 14);
        if (!_returnBar.Visible)
        {
            _returnBar.Show();
        }
        _returnBar.TopMost = true;
    }

    private void ReturnFromGameToKiosk()
    {
        ReturnFromGameToKiosk(null, null);
    }

    private void ReturnFromGameToKiosk(string? gameName, string? reason)
    {
        if (IsDisposed)
        {
            return;
        }

        _launchWatchdog.Stop();
        var tracker = _gameTracker;
        _gameTracker = null;
        try
        {
            tracker?.TerminateSessionProcesses();
        }
        catch (Exception ex)
        {
            KioskLog.Write($"Session process cleanup error: {ex.Message}");
        }
        tracker?.Dispose();

        var wasGameRunning = _isGameRunning;
        _isGameRunning = false;
        _gameWindowActive = false;
        _pendingGameTitle = "";
        if (_returnBar.Visible)
        {
            _returnBar.Hide();
        }

        ApplyBlockerMode();
        if (!_keyboardBlocker.IsInstalled)
        {
            _keyboardBlocker.Install();
        }

        if (IsHandleCreated)
        {
            if (WindowState != FormWindowState.Normal)
            {
                WindowState = FormWindowState.Normal;
            }
            if (!Visible)
            {
                Show();
            }
            EnforceFullscreenTopMost(activate: true);
            _webView.Focus();
        }

        if (wasGameRunning || !string.IsNullOrEmpty(reason))
        {
            KioskLog.Write($"Returned to kiosk: game='{gameName}' reason='{reason}'");
            PostMessageToWeb(new
            {
                type = "game_exited",
                game = gameName ?? "",
                reason = reason ?? ""
            });
        }
    }

    private void PostMessageToWeb(object payload)
    {
        if (_webView.CoreWebView2 is null)
        {
            return;
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        _webView.CoreWebView2.PostWebMessageAsJson(json);
    }

    private void EnforceFullscreenTopMost(bool activate)
    {
        // Skip only while the real game window owns the screen (kiosk minimized on purpose).
        if (IsDisposed || !IsHandleCreated || (_isGameRunning && _gameWindowActive))
        {
            return;
        }

        var bounds = Screen.FromControl(this).Bounds;
        Bounds = bounds;
        TopMost = true;

        var flags = SwpShowWindow | (activate ? 0u : SwpNoActivate);
        SetWindowPos(Handle, HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);

        if (activate)
        {
            Activate();
        }
    }

    private void TriggerAdminExit()
    {
        if (_allowAdminExit || IsDisposed)
        {
            return;
        }

        _allowAdminExit = true;
        _hookWatchdog.Stop();
        _gameTracker?.Dispose();
        _gameTracker = null;
        _keyboardBlocker.Uninstall();
        if (_returnBar.Visible)
        {
            _returnBar.Close();
        }
        Close();
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "")
    {
        if (!el.TryGetProperty(prop, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? fallback,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    private sealed class ReturnBarForm : Form
    {
        public ReturnBarForm(Action onReturnClick)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(192, 38);
            BackColor = Color.FromArgb(15, 23, 42);

            var button = new Button
            {
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Text = "◀  KIOSKGA QAYTISH",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(34, 211, 238),
                BackColor = Color.FromArgb(15, 23, 42),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(34, 211, 238);
            button.FlatAppearance.BorderSize = 1;
            button.Click += (_, _) => onReturnClick();

            Controls.Add(button);
        }

        protected override bool ShowWithoutActivation => true;
    }
}
