using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MatrixKiosk;

/// <summary>
/// Watches the game started from the kiosk and raises a callback only when the real
/// main game process finishes.
///
/// Important behaviour:
///   - No automatic kiosk restore during the startup grace period (default 25 s), because
///     Steam / TLauncher / splash bootstrappers may show a window and exit before the real
///     game process starts.
///   - A launcher/bootstrap process exiting is NOT treated as "game finished".
///   - The main game is detected by: monitor/Steam install folder, child processes of the
///     launcher (including javaw.exe), or a new visible window (for shell shortcuts).
///   - A process must stay alive for at least minGameRunSeconds before it counts as a real
///     game, so short-lived bootstrap/launcher helpers never trigger a restore.
///   - If no game process is ever detected, the kiosk never restores itself automatically;
///     the user uses the "KIOSKGA QAYTISH" button (or the game process eventually exits).
/// </summary>
internal sealed class GameSessionTracker : IDisposable
{
    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);
    private const int TickIntervalMs = 1000;
    private const int PendingRelatedMaxSeconds = 60;

    /// <summary>System/helper processes that must never be tracked as a game.</summary>
    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "lsaiso", "svchost", "dwm", "fontdrvhost", "spoolsv", "explorer", "sihost", "taskhostw",
        "ctfmon", "dllhost", "runtimebroker", "startmenuexperiencehost", "searchhost", "searchapp",
        "textinputhost", "applicationframehost", "shellexperiencehost", "lockapp", "logonui",
        "securityhealthsystray", "securityhealthservice", "msmpeng", "nissrv", "conhost",
        "openconsole", "windowsterminal", "systemsettings", "taskmgr", "cmd", "wscript", "cscript", "steam", "steamwebhelper",
        "steamservice", "crashpad_handler", "crashreporter", "steamerrorreporter", "werfault",
        "crashsender", "crashreportclient", "gameoverlayui", "easyanticheat", "easyanticheat_eos",
        "beservice", "battleye", "vgtray", "riotclientservices", "riotclientux", "matrixkiosk"
    };

    /// <summary>
    /// Launcher processes that stay open while a separate game process runs. They are tracked
    /// for child-process discovery, but their own exit never ends the game session.
    /// </summary>
    private static readonly HashSet<string> KnownLauncherNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "tlauncher", "steam", "steamwebhelper", "steamservice", "epicgameslauncher",
        "battle.net", "riotclient", "riotclientservices", "riotclientux", "origin", "eaapp",
        "eadesktop", "upc", "ubisoftconnect", "uplay", "minecraftlauncher",
        "rockstargameslauncher", "socialclubhelper", "goggalaxy", "playnite", "launcher"
    };

    private readonly System.Windows.Forms.Timer _timer;
    private readonly string _gameTitle;
    private readonly string _launchType;
    private readonly string _monitorDirectory;
    private readonly string _windowsDirectory;
    private readonly string _kioskDirectory;
    private readonly int _rootPid;
    private readonly int _ownPid;
    private readonly int _startupGraceSeconds;
    private readonly int _minGameRunSeconds;
    private readonly int _exitGraceSeconds;
    private bool _allowVisibleWindowFallback;
    private readonly Action<string> _onEnded;

    private Process? _rootProcess;
    private readonly HashSet<int> _knownPids = new();

    // Root PID + every process that descends from it (including intermediate launchers/helpers).
    // Kept even after a process exits so late children can still be linked to the launcher.
    private readonly HashSet<int> _relatedPids = new();

    // Current main-game candidates: pid -> process start time.
    private readonly Dictionary<int, DateTime> _gameProcesses = new();

    // Related processes that did not have a window at first check; re-checked for a while.
    private readonly Dictionary<int, DateTime> _pendingRelated = new();

    // Processes started by this game session (root + descendants + detected game processes).
    // Used to clean up leftovers when the session ends; pre-existing processes are never touched.
    private readonly Dictionary<int, DateTime> _sessionProcesses = new();
    private readonly HashSet<int> _preExistingPids = new();
    private readonly Dictionary<string, IntPtr> _preExistingVisibleWindows = new(StringComparer.OrdinalIgnoreCase);

    private readonly Action<IntPtr>? _onGameStarted;
    private string _rootProcessName = "";
    private string _rootDirectory = "";
    private bool _gameStartedNotified;

    private DateTime _launchedAt;
    private DateTime _lastGameAliveAt;
    private bool _rootIsKnownLauncher;
    private bool _realGameObserved;
    private bool _ended;
    private bool _started;

    public GameSessionTracker(
        string gameTitle,
        string launchType,
        Process? rootProcess,
        string monitorDirectory,
        int startupGraceSeconds,
        int minGameRunSeconds,
        int exitGraceSeconds,
        Action<string> onEnded,
        Action<IntPtr>? onGameStarted = null)
    {
        _gameTitle = gameTitle;
        _launchType = string.IsNullOrWhiteSpace(launchType) ? "exe" : launchType;
        _rootProcess = rootProcess;
        _monitorDirectory = (monitorDirectory ?? "").TrimEnd('\\');
        _startupGraceSeconds = Math.Clamp(startupGraceSeconds, 5, 180);
        _minGameRunSeconds = Math.Clamp(minGameRunSeconds, 2, 60);
        _exitGraceSeconds = Math.Clamp(exitGraceSeconds, 1, 30);
        _onEnded = onEnded;
        _onGameStarted = onGameStarted;

        _rootPid = rootProcess?.Id ?? 0;
        _ownPid = Environment.ProcessId;
        _windowsDirectory = (Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows").TrimEnd('\\');
        _kioskDirectory = AppContext.BaseDirectory.TrimEnd('\\');

        _timer = new System.Windows.Forms.Timer { Interval = TickIntervalMs };
        _timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _launchedAt = DateTime.UtcNow;
        _lastGameAliveAt = _launchedAt;

        if (_rootPid != 0)
        {
            _rootProcessName = TryGetProcessName(_rootProcess);
        }
        CapturePreExistingProcesses();

        if (_rootPid != 0)
        {
            _knownPids.Add(_rootPid);
            _relatedPids.Add(_rootPid);

            var rootPath = TryGetPath(_rootProcess);
            _rootDirectory = (Path.GetDirectoryName(rootPath) ?? "").TrimEnd('\\');
            var rootStart = TryGetStartTime(_rootProcess) ?? _launchedAt;
            var rootName = _rootProcessName;

            // Launcher-type launches (TLauncher, generic launcher) and Steam must never track
            // the launcher/root process itself as the game: it may stay open after the real game
            // exits, or exit long before the real game starts. Only a direct game exe
            // (launchType "exe") or a Java/.jar game is treated as the game right away.
            var rootIsJava = IsJavaProcessName(rootName);
            _rootIsKnownLauncher = KnownLauncherNames.Contains(rootName) ||
                                   (_launchType is "launcher" or "steam" && !rootIsJava);

            if (!_rootIsKnownLauncher && !IsExcludedName(rootName))
            {
                AddGameProcess(_rootPid, rootStart);
                TrackSessionProcess(_rootPid, rootStart, rootName, rootPath);
            }
            else if (!IsExcludedName(rootName) && !IsExcludedSystemPath(rootPath))
            {
                // Launcher root itself is not the game, but if this session started it we
                // may close it again when the session is over.
                TrackSessionProcess(_rootPid, rootStart, rootName, rootPath);
            }
        }

        // Shell shortcuts (rootPid 0) and launchers may spawn the game through another process,
        // so a newly appearing visible window is accepted as a game signal. For Steam the real
        // game is reliably found in the install folder (appmanifest installdir / steamapps\common),
        // so unrelated new windows are ignored to avoid false "game finished" detections.
        _allowVisibleWindowFallback = _launchType != "steam" &&
                                      (_rootPid == 0 || _rootIsKnownLauncher || _launchType == "launcher");

        _timer.Start();
    }

    public void Dispose()
    {
        _ended = true;
        try
        {
            _timer.Stop();
            _timer.Dispose();
        }
        catch
        {
            // Ignore timer teardown issues
        }

        try
        {
            _rootProcess?.Dispose();
        }
        catch
        {
            // Ignore
        }

        _rootProcess = null;
        _gameProcesses.Clear();
        _pendingRelated.Clear();
        _relatedPids.Clear();
        _sessionProcesses.Clear();
        _preExistingPids.Clear();
        _preExistingVisibleWindows.Clear();
    }

    /// <summary>
    /// Stops processes that were started by this game session and are still alive (game,
    /// launcher, helper/crash-handler). Processes that existed before the launch are never
    /// touched. Safe to call multiple times.
    /// </summary>
    public void TerminateSessionProcesses()
    {
        if (_sessionProcesses.Count == 0)
        {
            return;
        }

        var killed = 0;
        // Stop children/games first and the root launcher last so it cannot immediately respawn them.
        var ordered = _sessionProcesses
            .OrderBy(kv => kv.Key == _rootPid ? 1 : 0)
            .ToList();

        foreach (var (pid, expectedStart) in ordered)
        {
            if (pid <= 4 || pid == _ownPid)
            {
                continue;
            }

            if (_preExistingPids.Contains(pid) && pid != _rootPid)
            {
                continue;
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    continue;
                }

                var name = process.ProcessName;
                if (IsExcludedName(name))
                {
                    continue;
                }

                var path = TryGetPath(process);
                if (IsExcludedSystemPath(path) || IsOwnProcessPath(path))
                {
                    continue;
                }

                var actualStart = TryGetStartTime(process);
                if (actualStart is null ||
                    (actualStart.Value - expectedStart).Duration() > TimeSpan.FromSeconds(2))
                {
                    // PID was reused by an unrelated process.
                    continue;
                }

                KioskLog.Write($"Session cleanup: stopping leftover {name} pid={pid} for '{_gameTitle}'");
                process.Kill();
                killed++;
            }
            catch
            {
                // Process already exited or cannot be stopped; nothing else to do.
            }
        }

        _sessionProcesses.Clear();
        if (killed > 0)
        {
            KioskLog.Write($"Session cleanup: stopped {killed} leftover process(es) for '{_gameTitle}'");
        }
    }

    private void CapturePreExistingProcesses()
    {
        foreach (var entry in CaptureProcessSnapshot())
        {
            if (entry.Pid <= 4 || entry.Pid == _ownPid || entry.Pid == _rootPid)
            {
                continue;
            }

            _preExistingPids.Add(entry.Pid);

            var name = Path.GetFileNameWithoutExtension(entry.Name);
            if (string.IsNullOrEmpty(_rootProcessName) ||
                !name.Equals(_rootProcessName, StringComparison.OrdinalIgnoreCase) ||
                _preExistingVisibleWindows.ContainsKey(name))
            {
                // Only same-name existing windows are needed (borrowed wrapper detection).
                continue;
            }

            var process = TryGetProcess(entry.Pid);
            if (process is null)
            {
                continue;
            }

            try
            {
                if (TryGetWindowHandle(process, out var hwnd))
                {
                    _preExistingVisibleWindows[name] = hwnd;
                }
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private void TrackSessionProcess(int pid, DateTime startTime, string name, string? path)
    {
        if (pid <= 4 || pid == _ownPid || IsExcludedName(name) ||
            IsExcludedSystemPath(path) || IsOwnProcessPath(path))
        {
            return;
        }

        if (_preExistingPids.Contains(pid) && pid != _rootPid)
        {
            return;
        }

        _sessionProcesses.TryAdd(pid, startTime);
    }

    private void NotifyGameStarted(IntPtr hwnd)
    {
        if (_gameStartedNotified || _ended)
        {
            return;
        }

        _gameStartedNotified = true;
        try
        {
            _onGameStarted?.Invoke(hwnd);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GameSessionTracker: onGameStarted error: {ex}");
        }
    }

    private bool IsSameRootApp(string name, string? path)
    {
        if (_rootPid == 0 || _rootIsKnownLauncher ||
            string.IsNullOrEmpty(_rootProcessName) || string.IsNullOrEmpty(_rootDirectory) ||
            string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (!name.Equals(_rootProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var directory = (Path.GetDirectoryName(path) ?? "").TrimEnd('\\');
        return string.Equals(directory, _rootDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetWindowHandle(Process process, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        var pid = 0;
        try
        {
            pid = process.Id;
            process.Refresh();
            hwnd = process.MainWindowHandle;
            if (hwnd != IntPtr.Zero)
            {
                return true;
            }
        }
        catch
        {
            // Fall through to window enumeration by PID.
        }

        if (pid <= 4)
        {
            return false;
        }

        return TryFindVisibleWindow(pid, out hwnd);
    }

    private static bool TryFindVisibleWindow(int pid, out IntPtr hwnd)
    {
        var found = IntPtr.Zero;
        EnumWindows((candidate, _) =>
        {
            try
            {
                if (!IsWindowVisible(candidate))
                {
                    return true;
                }

                GetWindowThreadProcessId(candidate, out var windowPid);
                if (windowPid != (uint)pid)
                {
                    return true;
                }

                // Skip owned popups/tool windows; the main game window has no owner.
                if (GetWindow(candidate, GwOwner) != IntPtr.Zero)
                {
                    return true;
                }

                if (!GetWindowRect(candidate, out var rect))
                {
                    return true;
                }

                if (rect.Right - rect.Left < 40 || rect.Bottom - rect.Top < 40)
                {
                    return true;
                }

                found = candidate;
                return false;
            }
            catch
            {
                return true;
            }
        }, IntPtr.Zero);

        hwnd = found;
        return found != IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private const uint GwOwner = 4;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private void AddGameProcess(int pid, DateTime startTime)
    {
        if (!_gameProcesses.ContainsKey(pid))
        {
            _gameProcesses[pid] = startTime;
        }

        _lastGameAliveAt = DateTime.UtcNow;
    }

    private void Tick()
    {
        if (_ended)
        {
            return;
        }

        try
        {
            Evaluate();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GameSessionTracker: tick error: {ex}");
        }
    }

    private void Evaluate()
    {
        var now = DateTime.UtcNow;
        var snapshot = CaptureProcessSnapshot();
        var byPid = new Dictionary<int, ProcessEntry>(snapshot.Count);
        foreach (var entry in snapshot)
        {
            byPid[entry.Pid] = entry;
        }

        // 1. Evaluate processes that appeared after the game was launched.
        var minStartTime = _launchedAt.AddSeconds(-3);
        foreach (var entry in snapshot)
        {
            if (entry.Pid <= 4 || entry.Pid == _ownPid || !_knownPids.Add(entry.Pid))
            {
                continue;
            }

            var process = TryGetProcess(entry.Pid);
            if (process is null)
            {
                continue;
            }

            try
            {
                var startTime = TryGetStartTime(process);
                if (startTime is null || startTime < minStartTime)
                {
                    continue;
                }

                var path = TryGetPath(process);
                if (IsExcludedSystemPath(path) || IsOwnProcessPath(path))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(entry.Name);
                var isGameLocation = IsGameLocation(path);
                var isRelated = IsRelatedToRoot(entry, byPid);
                var isSameRootApp = IsSameRootApp(name, path);
                var isRelatedOrSameApp = isRelated || isSameRootApp;
                var isLauncherName = KnownLauncherNames.Contains(name);
                var isExcludedName = ExcludedProcessNames.Contains(name);

                if (isRelatedOrSameApp)
                {
                    // Remember every descendant so a chain launcher -> helper -> game still links.
                    _relatedPids.Add(entry.Pid);
                    TrackSessionProcess(entry.Pid, startTime.Value, name, path);
                }

                if (entry.Pid == _rootPid)
                {
                    // Root was already classified in Start(); no late reclassification needed.
                    continue;
                }

                if (isGameLocation || isSameRootApp)
                {
                    // Definitive game location (Steam appmanifest installdir / steamapps\common)
                    // or a second process of the same non-launcher app (for example a new
                    // BlueStacks HD-Player instance started by the background service).
                    AddGameProcess(entry.Pid, startTime.Value);
                    TrackSessionProcess(entry.Pid, startTime.Value, name, path);
                    continue;
                }

                if (isRelatedOrSameApp)
                {
                    if (isExcludedName || isLauncherName)
                    {
                        // Intermediate launcher/helper: only kept in _relatedPids for discovery.
                        continue;
                    }

                    var hasWindow = HasVisibleWindow(process);
                    if (hasWindow || IsJavaProcessName(name))
                    {
                        AddGameProcess(entry.Pid, startTime.Value);
                    }
                    else
                    {
                        // Window may appear a moment later (splash-free child game).
                        _pendingRelated[entry.Pid] = startTime.Value;
                    }
                    continue;
                }

                if (_allowVisibleWindowFallback && !isExcludedName && !isLauncherName && HasVisibleWindow(process))
                {
                    AddGameProcess(entry.Pid, startTime.Value);
                    TrackSessionProcess(entry.Pid, startTime.Value, name, path);
                }
            }
            finally
            {
                process.Dispose();
            }
        }

        // 1b. Re-check related processes that had no visible window at first sight.
        if (_pendingRelated.Count > 0)
        {
            foreach (var pending in _pendingRelated.ToList())
            {
                var pid = pending.Key;
                var startTime = pending.Value;

                if ((now - startTime).TotalSeconds > PendingRelatedMaxSeconds)
                {
                    _pendingRelated.Remove(pid);
                    continue;
                }

                var process = TryGetProcess(pid);
                if (process is null)
                {
                    _pendingRelated.Remove(pid);
                    continue;
                }

                try
                {
                    if (HasVisibleWindow(process))
                    {
                        AddGameProcess(pid, startTime);
                        _pendingRelated.Remove(pid);
                    }
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        // 2. Refresh liveness of tracked main-game processes.
        foreach (var tracked in _gameProcesses.ToList())
        {
            var pid = tracked.Key;
            var startTime = tracked.Value;

            if (!IsTrackedProcessAlive(pid))
            {
                // Use the real process run time even if it exited between two ticks, so a
                // legitimate short game/session is still recognized (while launcher helpers
                // younger than minGameRunSeconds are ignored).
                if ((now - startTime).TotalSeconds >= _minGameRunSeconds)
                {
                    _realGameObserved = true;
                }

                _gameProcesses.Remove(pid);
                continue;
            }

            _lastGameAliveAt = now;
            var runSeconds = (now - startTime).TotalSeconds;

            // Short-lived bootstrap/launcher windows (< minGameRunSeconds) never count as
            // "the real game has started and finished".
            if (runSeconds >= _minGameRunSeconds)
            {
                _realGameObserved = true;
            }

            if (!_gameStartedNotified)
            {
                // Only hand the screen over once a real visible window exists; minimizing the
                // kiosk without a focus target would expose the Windows desktop.
                var gameProcess = TryGetProcess(pid);
                if (gameProcess is not null)
                {
                    try
                    {
                        if (TryGetWindowHandle(gameProcess, out var hwnd))
                        {
                            NotifyGameStarted(hwnd);
                        }
                    }
                    finally
                    {
                        gameProcess.Dispose();
                    }
                }
            }
        }

        if (!_gameStartedNotified)
        {
            // Launcher UI windows (TLauncher etc.): once the launcher window is on screen the
            // kiosk may step aside so the user can interact with it.
            if (_rootPid != 0 && _rootIsKnownLauncher && _rootProcess is not null)
            {
                try
                {
                    if (!_rootProcess.HasExited && TryGetWindowHandle(_rootProcess, out var rootHwnd))
                    {
                        NotifyGameStarted(rootHwnd);
                    }
                }
                catch
                {
                    // Root already exited.
                }
            }
            else if (_rootPid != 0 && !_rootIsKnownLauncher &&
                     !string.IsNullOrEmpty(_rootProcessName) &&
                     !IsTrackedProcessAlive(_rootPid) &&
                     _preExistingVisibleWindows.TryGetValue(_rootProcessName, out var borrowedHwnd) &&
                     IsWindowVisible(borrowedHwnd))
            {
                // A wrapper process (for example BlueStacks HD-Player when the instance is
                // already running) handed the launch to an existing visible process and exited.
                NotifyGameStarted(borrowedHwnd);
            }
        }

        // 3. Only restore the kiosk when a real game ran and has now exited, the startup grace
        //    period is over, and the exit grace period passed. If nothing real was ever
        //    detected, the session stays minimized until the user clicks "KIOSKGA QAYTISH".
        if (!_realGameObserved || _gameProcesses.Count > 0)
        {
            return;
        }

        var sinceLaunch = now - _launchedAt;
        var sinceLastAlive = now - _lastGameAliveAt;

        if (sinceLaunch.TotalSeconds >= _startupGraceSeconds &&
            sinceLastAlive.TotalSeconds >= _exitGraceSeconds)
        {
            End("O'yin yopildi.");
        }
    }

    private void End(string reason)
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        try
        {
            _timer.Stop();
        }
        catch
        {
            // Ignore
        }

        Debug.WriteLine($"GameSessionTracker: session for '{_gameTitle}' ended: {reason}");
        _onEnded(reason);
    }

    private bool IsTrackedProcessAlive(int pid)
    {
        if (pid == _rootPid && _rootProcess is not null)
        {
            try
            {
                return !_rootProcess.HasExited;
            }
            catch
            {
                // Fall through to process lookup
            }
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // Process no longer exists
        }
        catch
        {
            // Access denied or transient error: assume alive rather than ending the session early.
            return true;
        }
    }

    private bool IsRelatedToRoot(ProcessEntry entry, Dictionary<int, ProcessEntry> byPid)
    {
        if (_rootPid == 0)
        {
            return false;
        }

        var parentPid = entry.ParentPid;
        for (var depth = 0; depth < 32 && parentPid > 4; depth++)
        {
            // Check the root PID directly as well, so discovery does not depend on the order
            // in which processes of the same snapshot were walked.
            if (parentPid == _rootPid || _relatedPids.Contains(parentPid))
            {
                return true;
            }

            if (!byPid.TryGetValue(parentPid, out var parent))
            {
                return false;
            }

            if (parent.ParentPid == parentPid)
            {
                return false;
            }

            parentPid = parent.ParentPid;
        }

        return false;
    }

    private bool IsExcludedSystemPath(string? path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.StartsWith(_windowsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsOwnProcessPath(string? path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.StartsWith(_kioskDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsInSteamCommonPath(string? path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsInMonitorDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(_monitorDirectory))
        {
            return false;
        }

        return path.StartsWith(_monitorDirectory + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsGameLocation(string? path)
    {
        return IsInMonitorDirectory(path) || IsInSteamCommonPath(path);
    }

    private static bool IsExcludedName(string name)
    {
        return ExcludedProcessNames.Contains(name);
    }

    private static bool IsJavaProcessName(string name)
    {
        return name.Equals("javaw", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("java", StringComparison.OrdinalIgnoreCase);
    }

    private static string TryGetProcessName(Process? process)
    {
        if (process is null)
        {
            return "";
        }

        try
        {
            return process.ProcessName;
        }
        catch
        {
            return "";
        }
    }

    private static bool HasVisibleWindow(Process process)
    {
        return TryGetWindowHandle(process, out _);
    }

    private static string? TryGetPath(Process? process)
    {
        if (process is null)
        {
            return null;
        }

        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static DateTime? TryGetStartTime(Process? process)
    {
        if (process is null)
        {
            return null;
        }

        try
        {
            // Process.StartTime is local time; all tracker timestamps are UTC.
            return process.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;
        }
    }

    private static Process? TryGetProcess(int pid)
    {
        try
        {
            return Process.GetProcessById(pid);
        }
        catch
        {
            return null;
        }
    }

    private static List<ProcessEntry> CaptureProcessSnapshot()
    {
        var result = new List<ProcessEntry>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
        {
            return result;
        }

        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                result.Add(new ProcessEntry(
                    (int)entry.th32ProcessID,
                    (int)entry.th32ParentProcessID,
                    entry.szExeFile ?? ""));
                entry.dwSize = (uint)Marshal.SizeOf<ProcessEntry32>();
            }
            while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return result;
    }

    private readonly record struct ProcessEntry(int Pid, int ParentPid, string Name);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string? szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
