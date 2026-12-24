using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MatrixKiosk;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL) that blocks system escape keys
/// (Windows keys, Alt+Tab, Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc, Alt+Space, optionally Alt+F4)
/// while the kiosk is active, and always lets admin exit hotkeys through
/// (Ctrl+Shift+Q and Ctrl+Alt+F12).
///
/// The hook can be switched to "game mode" at runtime via <see cref="BlockTaskSwitching"/>
/// and <see cref="BlockAltF4"/> without unhooking, so admin hotkeys keep working while a game runs.
/// </summary>
public sealed class KeyboardBlocker : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const int VkTab = 0x09;
    private const int VkEscape = 0x1B;
    private const int VkSpace = 0x20;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkApps = 0x5D;
    private const int VkQ = 0x51;
    private const int VkF4 = 0x73;
    private const int VkF12 = 0x7B;
    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const int VkMenu = 0x12;

    private const uint LlkhfAltDown = 0x20;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    // Keeps track of the installed hook so it can be removed from ProcessExit /
    // unhandled-exception handlers even if the owning form never gets disposed.
    private static readonly object ActiveSync = new();
    private static KeyboardBlocker? _activeInstance;

    private readonly object _sync = new();
    private readonly LowLevelKeyboardProc _hookProc;
    private readonly Action _onAdminExit;
    private IntPtr _hookId = IntPtr.Zero;

    private volatile bool _blockTaskSwitching = true;
    private volatile bool _blockAltF4 = true;

    public KeyboardBlocker(Action onAdminExit)
    {
        _onAdminExit = onAdminExit ?? throw new ArgumentNullException(nameof(onAdminExit));
        // Stored in a field so the GC never collects the delegate while the hook is installed.
        _hookProc = HookCallback;
    }

    /// <summary>Blocks Windows keys, Alt+Tab, Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc and Alt+Space.</summary>
    public bool BlockTaskSwitching
    {
        get => _blockTaskSwitching;
        set => _blockTaskSwitching = value;
    }

    /// <summary>Blocks Alt+F4.</summary>
    public bool BlockAltF4
    {
        get => _blockAltF4;
        set => _blockAltF4 = value;
    }

    public bool IsInstalled
    {
        get
        {
            lock (_sync)
            {
                return _hookId != IntPtr.Zero;
            }
        }
    }

    public int LastInstallError { get; private set; }

    /// <summary>Installs the hook. Safe to call multiple times (idempotent).</summary>
    public bool Install()
    {
        lock (_sync)
        {
            if (_hookId != IntPtr.Zero)
            {
                return true;
            }

            try
            {
                // For WH_KEYBOARD_LL the hMod parameter is not used to locate the callback,
                // but passing the main module handle is the documented, reliable choice.
                var moduleHandle = GetModuleHandle(null);
                _hookId = SetWindowsHookEx(WhKeyboardLl, _hookProc, moduleHandle, 0);
                if (_hookId == IntPtr.Zero)
                {
                    LastInstallError = Marshal.GetLastWin32Error();
                    Debug.WriteLine($"KeyboardBlocker: SetWindowsHookEx failed (Win32 error {LastInstallError}).");
                    return false;
                }

                LastInstallError = 0;
                lock (ActiveSync)
                {
                    _activeInstance = this;
                }
                return true;
            }
            catch (Exception ex)
            {
                LastInstallError = Marshal.GetLastWin32Error();
                Debug.WriteLine($"KeyboardBlocker: Install threw: {ex}");
                _hookId = IntPtr.Zero;
                return false;
            }
        }
    }

    /// <summary>Removes the hook. Safe to call multiple times (idempotent).</summary>
    public void Uninstall()
    {
        lock (_sync)
        {
            var id = _hookId;
            _hookId = IntPtr.Zero;
            if (id == IntPtr.Zero)
            {
                return;
            }

            try
            {
                UnhookWindowsHookEx(id);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"KeyboardBlocker: UnhookWindowsHookEx threw: {ex}");
            }

            lock (ActiveSync)
            {
                if (ReferenceEquals(_activeInstance, this))
                {
                    _activeInstance = null;
                }
            }
        }
    }

    /// <summary>
    /// Best-effort unhook used from AppDomain.ProcessExit / unhandled exception handlers.
    /// </summary>
    public static void EmergencyUninstall()
    {
        KeyboardBlocker? instance;
        lock (ActiveSync)
        {
            instance = _activeInstance;
            _activeInstance = null;
        }

        instance?.Uninstall();
    }

    public void Dispose()
    {
        Uninstall();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var msg = wParam.ToInt32();
                var isKeyDown = msg == WmKeyDown || msg == WmSysKeyDown;
                var isKeyUp = msg == WmKeyUp || msg == WmSysKeyUp;

                if (isKeyDown || isKeyUp)
                {
                    var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                    var vk = (int)info.vkCode;
                    var altDown = (info.flags & LlkhfAltDown) != 0 || IsKeyDown(VkMenu);
                    var ctrlDown = IsKeyDown(VkControl);
                    var shiftDown = IsKeyDown(VkShift);

                    // Admin exit hotkeys always win, even while a game is running and blocking is off.
                    if (isKeyDown &&
                        ((ctrlDown && shiftDown && vk == VkQ) || (ctrlDown && altDown && vk == VkF12)))
                    {
                        _onAdminExit();
                        return (IntPtr)1;
                    }

                    if (_blockTaskSwitching)
                    {
                        // Windows keys and the Context Menu key (Start menu / taskbar).
                        if (vk is VkLWin or VkRWin or VkApps)
                        {
                            return (IntPtr)1;
                        }

                        // While Win is held, swallow every other key too so shortcuts like
                        // Win+D / Win+R / Win+E never reach the shell even if the OS still
                        // considers the Win key pressed.
                        if (IsKeyDown(VkLWin) || IsKeyDown(VkRWin))
                        {
                            return (IntPtr)1;
                        }

                        // Ctrl+Esc (Start), Alt+Esc (window cycling), Ctrl+Shift+Esc (Task Manager).
                        if ((ctrlDown && vk == VkEscape) ||
                            (altDown && vk == VkEscape) ||
                            (ctrlDown && shiftDown && vk == VkEscape))
                        {
                            return (IntPtr)1;
                        }

                        // Alt+Tab (window switcher), Alt+Shift+Tab and Alt+Space (window menu).
                        if ((altDown && vk == VkTab) || (altDown && vk == VkSpace))
                        {
                            return (IntPtr)1;
                        }
                    }

                    if (_blockAltF4 && altDown && vk == VkF4)
                    {
                        return (IntPtr)1;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A hook callback must never throw, otherwise Windows silently removes the hook.
            Debug.WriteLine($"KeyboardBlocker: callback error: {ex}");
        }

        IntPtr hookId;
        lock (_sync)
        {
            hookId = _hookId;
        }

        return CallNextHookEx(hookId, nCode, wParam, lParam);
    }

    private static bool IsKeyDown(int vKey)
    {
        return (GetAsyncKeyState(vKey) & 0x8000) != 0;
    }
}
