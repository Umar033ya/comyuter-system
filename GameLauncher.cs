using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MatrixKiosk;

public sealed record GameLaunchRequest(
    string GameTitle,
    string LaunchType,
    string ExecutablePath,
    string Arguments,
    string WorkingDirectory,
    string SteamAppId);

public sealed record GameLaunchResult(
    bool Success,
    string Message,
    Process? Process,
    string LaunchType,
    string MonitorDirectory);

/// <summary>
/// Starts games in three ways:
///   exe      - direct executable / shortcut / batch file.
///   steam    - steam://rungameid/&lt;appId&gt; with Steam.exe -applaunch fallback.
///   launcher - TLauncher and other launchers (.exe, .lnk, or .jar via Java).
/// </summary>
public static class GameLauncher
{
    public static GameLaunchResult Launch(GameLaunchRequest request)
    {
        var title = string.IsNullOrWhiteSpace(request.GameTitle) ? "O'yin" : request.GameTitle.Trim();
        var rawType = (request.LaunchType ?? "").Trim().ToLowerInvariant();
        var exe = (request.ExecutablePath ?? "").Trim().Trim('"');
        var steamAppId = (request.SteamAppId ?? "").Trim();

        if (string.IsNullOrEmpty(steamAppId) && exe.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
        {
            steamAppId = ExtractSteamAppId(exe);
        }

        string launchType;
        switch (rawType)
        {
            case "steam":
                launchType = "steam";
                break;
            case "launcher":
            case "tlauncher":
            case "jar":
                launchType = "launcher";
                break;
            case "exe":
            case "direct":
            case "path":
                launchType = "exe";
                break;
            case "":
                if (!string.IsNullOrEmpty(steamAppId) || exe.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
                {
                    launchType = "steam";
                }
                else if (exe.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    launchType = "launcher";
                }
                else
                {
                    launchType = "exe";
                }
                break;
            default:
                return Fail(
                    $"Noma'lum launchType: '{request.LaunchType}'. Qo'llab-quvvatlanadigan turlar: \"exe\", \"steam\", \"tlauncher\" (yoki \"launcher\").",
                    "exe");
        }

        // No executable but a Steam App ID was supplied: treat it as a Steam launch.
        if (launchType == "exe" && string.IsNullOrEmpty(exe) && !string.IsNullOrEmpty(steamAppId))
        {
            launchType = "steam";
        }

        return launchType switch
        {
            "steam" => LaunchSteam(title, steamAppId),
            "launcher" => LaunchExecutable(title, launchType, exe, request.Arguments, request.WorkingDirectory),
            _ => LaunchExecutable(title, launchType, exe, request.Arguments, request.WorkingDirectory)
        };
    }

    private static GameLaunchResult LaunchSteam(string title, string appId)
    {
        if (string.IsNullOrWhiteSpace(appId) || !Regex.IsMatch(appId, @"^\d+$"))
        {
            return Fail(
                "Steam App ID ko'rsatilmagan yoki noto'g'ri. games.json da \"steamAppId\": \"730\" kabi raqam kiriting.",
                "steam");
        }

        var steamRoot = GameScanner.FindSteamRoot();
        if (string.IsNullOrEmpty(steamRoot))
        {
            return Fail(
                "Steam bu kompyuterda topilmadi (Steam.exe yo'li aniqlanmadi). Steam o'rnatilganini yoki standart papkada ekanini tekshiring.",
                "steam");
        }

        if (!GameScanner.TryFindSteamApp(appId, out var installDirectory, out _))
        {
            return Fail(
                $"Steam o'yini (App ID {appId}) bu kompyuterda o'rnatilmagan: appmanifest_{appId}.acf topilmadi. " +
                "Steam'da o'yinni o'rnating yoki games.json dagi steamAppId ni tekshiring.",
                "steam");
        }

        var monitorDirectory = Directory.Exists(installDirectory) ? installDirectory : "";
        var errors = new List<string>();

        // 1. Preferred: steam://rungameid/<appId> (lets Steam handle updates, DRM and overlays).
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://rungameid/{appId}",
                UseShellExecute = true
            });

            return new GameLaunchResult(
                true,
                $"{title} Steam orqali ishga tushirildi (App ID {appId}).",
                null,
                "steam",
                monitorDirectory);
        }
        catch (Exception ex)
        {
            errors.Add($"steam:// havolasi ochilmadi: {ex.Message}");
        }

        // 2. Fallback: Steam.exe -applaunch <appId>.
        var steamExe = Path.Combine(steamRoot, "Steam.exe");
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = steamExe,
                Arguments = $"-applaunch {appId}",
                WorkingDirectory = steamRoot,
                UseShellExecute = false
            });

            if (process is not null)
            {
                // Do not monitor the Steam client process itself - it stays alive after the game exits.
                process.Dispose();
                return new GameLaunchResult(
                    true,
                    $"{title} Steam orqali ishga tushirildi (Steam.exe -applaunch {appId}).",
                    null,
                    "steam",
                    monitorDirectory);
            }

            errors.Add("Steam.exe jarayoni boshlanmadi.");
        }
        catch (Exception ex)
        {
            errors.Add($"Steam.exe -applaunch xatosi: {ex.Message}");
        }

        return Fail($"Steam orqali ishga tushirib bo'lmadi. {string.Join(" | ", errors)}", "steam");
    }

    private static GameLaunchResult LaunchExecutable(
        string title,
        string launchType,
        string executablePath,
        string? rawArguments,
        string? rawWorkingDirectory)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            var hint = launchType == "launcher"
                ? "Launcher yo'li ko'rsatilmagan. games.json da \"executablePath\" ga TLauncher.exe yoki .jar fayl yo'lini kiriting."
                : "O'yin fayli (executablePath) ko'rsatilmagan. games.json da \"executablePath\" ni kiriting.";
            return Fail(hint, launchType);
        }

        var expanded = Environment.ExpandEnvironmentVariables(executablePath).Trim().Trim('"');
        if (!Path.IsPathRooted(expanded))
        {
            expanded = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, expanded));
        }

        if (!File.Exists(expanded) && !Path.HasExtension(expanded) && File.Exists(expanded + ".exe"))
        {
            expanded += ".exe";
        }

        if (!File.Exists(expanded))
        {
            return Fail(
                $"Fayl topilmadi: {expanded}. games.json dagi \"executablePath\" ni tekshiring yoki o'yinni o'rnating.",
                launchType);
        }

        var extension = Path.GetExtension(expanded).ToLowerInvariant();
        var arguments = (rawArguments ?? "").Trim();
        var workingDirectory = ResolveWorkingDirectory(rawWorkingDirectory, expanded);

        if (extension == ".jar")
        {
            return LaunchJar(title, launchType, expanded, arguments, workingDirectory);
        }

        var shellExecute = extension is ".lnk" or ".url" or ".bat" or ".cmd";
        try
        {
            // Some apps (for example Roblox Player) keep a hidden tray/background process
            // running. Launching the exe again then just hands off to that stale process
            // and exits without ever showing a game window. Clear hidden instances of the
            // same executable first; visible ones are left untouched.
            CleanupHiddenInstances(expanded);

            var startInfo = new ProcessStartInfo
            {
                FileName = expanded,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = shellExecute
            };

            var process = Process.Start(startInfo);
            if (!shellExecute && process is null)
            {
                return Fail($"{title} uchun jarayon boshlanmadi: {expanded}", launchType);
            }

            // For shortcuts (.lnk/.url) the shell may return null; the session tracker will
            // detect the real game window/process by scanning new processes.
            return new GameLaunchResult(
                true,
                $"{title} ishga tushirildi: {Path.GetFileName(expanded)}",
                process,
                launchType,
                workingDirectory);
        }
        catch (Win32Exception ex)
        {
            return Fail($"{title} ishga tushirilmadi: {ex.Message} (fayl: {expanded})", launchType);
        }
        catch (Exception ex)
        {
            return Fail($"{title} ishga tushirishda xatolik: {ex.Message}", launchType);
        }
    }

    private static void CleanupHiddenInstances(string executablePath)
    {
        try
        {
            var fullPath = Path.GetFullPath(executablePath);
            var processName = Path.GetFileNameWithoutExtension(fullPath);
            if (string.IsNullOrWhiteSpace(processName))
            {
                return;
            }

            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                    {
                        continue;
                    }

                    var processPath = process.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(processPath) ||
                        !string.Equals(Path.GetFullPath(processPath), fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero)
                    {
                        // A visible window exists (game/launcher already open): do not touch it.
                        continue;
                    }

                    KioskLog.Write($"Launch cleanup: terminating hidden instance {processName} pid={process.Id}");
                    process.Kill();
                    process.WaitForExit(2000);
                }
                catch (Exception ex)
                {
                    KioskLog.Write($"Launch cleanup: could not stop hidden {processName} instance: {ex.Message}");
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            KioskLog.Write($"Launch cleanup failed for '{executablePath}': {ex.Message}");
        }
    }

    private static GameLaunchResult LaunchJar(
        string title,
        string launchType,
        string jarPath,
        string arguments,
        string workingDirectory)
    {
        var javaExe = FindJavaExecutable();
        if (string.IsNullOrEmpty(javaExe))
        {
            return Fail(
                $".jar faylini ishga tushirish uchun Java topilmadi ({Path.GetFileName(jarPath)}). " +
                "Java o'rnating yoki JAVA_HOME / PATH ni sozlang.",
                launchType);
        }

        try
        {
            var fullArguments = $"-jar \"{jarPath}\"{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments)}";
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = javaExe,
                Arguments = fullArguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            });

            if (process is null)
            {
                return Fail($"{title} uchun Java jarayoni boshlanmadi: {javaExe}", launchType);
            }

            return new GameLaunchResult(
                true,
                $"{title} Java orqali ishga tushirildi: {Path.GetFileName(jarPath)}",
                process,
                launchType,
                workingDirectory);
        }
        catch (Exception ex)
        {
            return Fail($"{title} (.jar) ishga tushirishda xatolik: {ex.Message}", launchType);
        }
    }

    private static string ResolveWorkingDirectory(string? rawWorkingDirectory, string executablePath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(rawWorkingDirectory ?? "").Trim().Trim('"');
        if (!string.IsNullOrEmpty(expanded))
        {
            if (!Path.IsPathRooted(expanded))
            {
                expanded = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, expanded));
            }

            if (Directory.Exists(expanded))
            {
                return expanded;
            }
        }

        var exeDirectory = Path.GetDirectoryName(executablePath);
        return !string.IsNullOrEmpty(exeDirectory) && Directory.Exists(exeDirectory)
            ? exeDirectory
            : AppContext.BaseDirectory;
    }

    private static string? FindJavaExecutable()
    {
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            foreach (var name in new[] { "javaw.exe", "java.exe" })
            {
                var candidate = Path.Combine(Environment.ExpandEnvironmentVariables(javaHome.Trim()), "bin", name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            foreach (var name in new[] { "javaw.exe", "java.exe" })
            {
                try
                {
                    var candidate = Path.Combine(trimmed, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        return null;
    }

    private static string ExtractSteamAppId(string urlOrPath)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            return "";
        }

        var match = Regex.Match(urlOrPath, @"(?:rungameid/|applaunch\s+)(\d+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static GameLaunchResult Fail(string message, string launchType)
    {
        return new GameLaunchResult(false, message, null, launchType, "");
    }
}
