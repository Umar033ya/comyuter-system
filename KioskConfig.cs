using System.Text.Json;

namespace MatrixKiosk;

/// <summary>
/// Kiosk configuration loaded from kiosk.config.json (next to the executable,
/// or next to the project when running from a dev folder).
/// </summary>
public sealed class KioskConfig
{
    /// <summary>
    /// When false (default) the kiosk releases Win / Alt+Tab / Alt+Esc / Ctrl+Esc blocking
    /// while a game is running, so the game can use them. Admin hotkeys always stay active.
    /// Set to true to keep blocking those keys inside games as well.
    /// </summary>
    public bool BlockAltTabDuringGame { get; set; } = false;

    /// <summary>Keep Alt+F4 blocked while a game is running.</summary>
    public bool BlockAltF4DuringGame { get; set; } = false;

    /// <summary>Show the floating "KIOSKGA QAYTISH" button while a game is running.</summary>
    public bool ShowReturnBarDuringGame { get; set; } = true;

    /// <summary>
    /// Startup grace period (seconds) after a game launch. The kiosk never restores itself
    /// during this window, because Steam / TLauncher / splash bootstrappers may open a
    /// launcher window, exit, and only then start the real game process.
    /// </summary>
    public int GameStartupGraceSeconds { get; set; } = 30;

    /// <summary>
    /// A detected process must stay alive for at least this many seconds before it counts
    /// as the real game (short-lived bootstrap/launcher helpers are ignored).
    /// </summary>
    public int MinGameRunSeconds { get; set; } = 5;

    /// <summary>Grace period after the main game process exits before restoring the kiosk.</summary>
    public int GameExitGraceSeconds { get; set; } = 4;

    /// <summary>
    /// How long (seconds) the kiosk waits for the launched game/launcher window to appear
    /// before cancelling the launch and returning to the kiosk with an error message.
    /// During this time the kiosk stays fullscreen, topmost and locked so the desktop
    /// is never exposed while the game is still starting.
    /// </summary>
    public int GameLaunchTimeoutSeconds { get; set; } = 60;

    /// <summary>Reinstall the keyboard hook automatically if Windows drops it unexpectedly.</summary>
    public bool AutoReinstallHook { get; set; } = true;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static KioskConfig Load()
    {
        foreach (var path in CandidatePaths())
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                var json = File.ReadAllText(path);
                var config = JsonSerializer.Deserialize<KioskConfig>(json, ReadOptions);
                if (config is not null)
                {
                    return config.Normalize();
                }
            }
            catch
            {
                // Broken config must never prevent the kiosk from starting; use defaults.
            }
        }

        return new KioskConfig();
    }

    private KioskConfig Normalize()
    {
        GameStartupGraceSeconds = Math.Clamp(GameStartupGraceSeconds, 5, 180);
        MinGameRunSeconds = Math.Clamp(MinGameRunSeconds, 2, 60);
        GameExitGraceSeconds = Math.Clamp(GameExitGraceSeconds, 1, 30);
        GameLaunchTimeoutSeconds = Math.Clamp(GameLaunchTimeoutSeconds, 15, 240);
        return this;
    }

    private static IEnumerable<string> CandidatePaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "kiosk.config.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "kiosk.config.json")
        };

        foreach (var path in paths)
        {
            if (seen.Add(path))
            {
                yield return path;
            }
        }
    }
}
