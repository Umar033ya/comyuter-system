using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MatrixKiosk;

public sealed record ScannedGame(
    string Id,
    string Title,
    string Category,
    string Tag,
    string Description,
    string Emblem,
    string Icon,
    string AccentColor,
    string Gradient,
    string ExecutablePath,
    string Arguments,
    string WorkingDirectory,
    string Source,
    string IconUrl,
    string BannerUrl,
    bool IsInstalled,
    string LaunchType = "exe",
    string SteamAppId = "");

public static class GameScanner
{
    private const string IconsOrigin = "https://icons.local/";

    private static readonly HashSet<string> KnownLauncherOrGameKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "tlauncher", "minecraft", "ldplayer", "bluestacks", "standoff",
        "roblox", "google play games", "epic games", "riot", "valorant",
        "counter-strike", "cs2", "dota", "gta", "forza", "need for speed",
        "bloodstrike", "pubg", "free fire", "warzone", "apex", "fortnite",
        "powder", "standchillow"
    };

    private static readonly HashSet<string> ExcludedToolKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "analyzer", "studio", "manager", "management", "service", "services", "store",
        "server", "installer", "updater", "helper", "runtime", "redistributable",
        "sdk", "editor", "creator", "benchmark", "driver", "setup", "multi-instance",
        "multi instance", "tool", "launcher services"
    };

    private static readonly HashSet<string> IgnoredSteamAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "228980", // Steamworks Common Redistributables
        "1070560", // Steam Linux Runtime
        "1391110",
        "1493710",
        "1628350"
    };

    public static string IconsCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MatrixKiosk",
        "icons");

    public static List<ScannedGame> ScanAll(string wwwrootPath)
    {
        Directory.CreateDirectory(IconsCacheDirectory);

        var discovered = new List<ScannedGame>();
        var steamRoot = FindSteamRoot();

        // 1. Scan Steam & installed Steam games
        if (!string.IsNullOrEmpty(steamRoot))
        {
            var steamExe = Path.Combine(steamRoot, "Steam.exe");
            if (File.Exists(steamExe))
            {
                discovered.Add(new ScannedGame(
                    Id: "launcher-steam",
                    Title: "Steam",
                    Category: "Launcherlar",
                    Tag: "PC O'yinlar Platformasi",
                    Description: "Kompyuterdagi Steam kutubxonasi va barcha o'yinlarni boshqarish.",
                    Emblem: "STEAM",
                    Icon: "shield",
                    AccentColor: "#38bdf8",
                    Gradient: "linear-gradient(135deg, #0f172a 0%, #1e3a8a 60%, #38bdf8 125%)",
                    ExecutablePath: steamExe,
                    Arguments: "",
                    WorkingDirectory: steamRoot,
                    Source: "Steam",
                    IconUrl: CacheIconFromFile(steamExe, "launcher-steam"),
                    BannerUrl: "",
                    IsInstalled: true));
            }

            discovered.AddRange(ScanSteamGames(steamRoot));
        }

        // 2. Scan TLauncher / Minecraft
        var tlauncher = FindTLauncher();
        if (tlauncher is not null)
        {
            discovered.Add(tlauncher);
        }

        // 3. Scan LDPlayer
        discovered.AddRange(ScanLdPlayer());

        // 4. Scan Desktop & Public Desktop shortcuts (.lnk and .url)
        discovered.AddRange(ScanDesktopShortcuts(steamRoot));

        // 5. Merge with wwwroot/games.json (preserving rich descriptions/templates)
        var templateGames = LoadTemplateGames(wwwrootPath);
        return MergeGames(discovered, templateGames);
    }

    internal static string? FindSteamRoot()
    {
        var candidates = new List<string?>
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string,
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
            @"D:\Steam",
            @"D:\Program Files (x86)\Steam"
        };

        foreach (var shortcutPath in EnumerateDesktopFiles("*.lnk"))
        {
            if (Path.GetFileNameWithoutExtension(shortcutPath).Contains("Steam", StringComparison.OrdinalIgnoreCase))
            {
                var lnk = ResolveShortcut(shortcutPath);
                if (!string.IsNullOrEmpty(lnk.TargetPath) && File.Exists(lnk.TargetPath))
                {
                    candidates.Insert(0, Path.GetDirectoryName(lnk.TargetPath));
                }
            }
        }

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var normalized = candidate.Replace('/', '\\').Trim();
            if (Directory.Exists(normalized) && File.Exists(Path.Combine(normalized, "Steam.exe")))
            {
                return normalized;
            }
        }

        return null;
    }

    private static List<ScannedGame> ScanSteamGames(string steamRoot)
    {
        var results = new List<ScannedGame>();
        var libraries = GetSteamLibraryPaths(steamRoot);

        foreach (var lib in libraries)
        {
            var steamAppsDir = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamAppsDir))
            {
                continue;
            }

            foreach (var acfPath in Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf"))
            {
                try
                {
                    var text = File.ReadAllText(acfPath);
                    var appId = MatchVdfValue(text, "appid");
                    var name = MatchVdfValue(text, "name");
                    var installDir = MatchVdfValue(text, "installdir");

                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (IgnoredSteamAppIds.Contains(appId) ||
                        name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Only fully installed apps (StateFlags bit 4 = StateFullyInstalled).
                    var stateFlagsRaw = MatchVdfValue(text, "StateFlags");
                    if (!string.IsNullOrWhiteSpace(stateFlagsRaw) &&
                        int.TryParse(stateFlagsRaw, out var stateFlags) &&
                        (stateFlags & 4) == 0)
                    {
                        continue;
                    }

                    var gameFolder = string.IsNullOrWhiteSpace(installDir)
                        ? ""
                        : Path.Combine(steamAppsDir, "common", installDir);
                    if (!string.IsNullOrWhiteSpace(installDir) && !Directory.Exists(gameFolder))
                    {
                        // Leftover manifest/folder without the actual game files.
                        continue;
                    }

                    var bannerUrl = FindSteamBanner(steamRoot, appId);
                    var iconUrl = FindSteamIcon(steamRoot, appId, lib, installDir);
                    var category = InferCategory(name, fallback: "Arkada");

                    results.Add(new ScannedGame(
                        Id: $"steam-{appId}",
                        Title: name,
                        Category: category,
                        Tag: "Steam O'yini",
                        Description: $"{name} — Steam kutubxonasida o'rnatilgan o'yin.",
                        Emblem: BuildEmblem(name),
                        Icon: InferIconKey(category),
                        AccentColor: category == "Shooter / FPS" ? "#f59e0b" : "#22d3ee",
                        Gradient: InferGradient(category),
                        ExecutablePath: $"steam://rungameid/{appId}",
                        Arguments: "",
                        WorkingDirectory: Directory.Exists(gameFolder) ? gameFolder : steamRoot,
                        Source: "Steam",
                        IconUrl: iconUrl,
                        BannerUrl: bannerUrl,
                        IsInstalled: true,
                        LaunchType: "steam",
                        SteamAppId: appId));
                }
                catch
                {
                    // Skip unreadable manifest
                }
            }
        }

        return results;
    }

    internal static List<string> GetSteamLibraryPaths(string steamRoot)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };
        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
        {
            return paths.ToList();
        }

        try
        {
            var content = File.ReadAllText(vdfPath);
            var matches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            foreach (Match match in matches)
            {
                var raw = match.Groups[1].Value.Replace(@"\\", @"\").Trim();
                if (Directory.Exists(raw))
                {
                    paths.Add(raw);
                }
            }
        }
        catch
        {
            // Fallback to main steamRoot
        }

        return paths.ToList();
    }

    /// <summary>
    /// Looks up an installed Steam app by its App ID across all Steam libraries.
    /// Returns false when Steam or the appmanifest_&lt;appId&gt;.acf file is missing.
    /// </summary>
    internal static bool TryFindSteamApp(string appId, out string installDirectory, out string steamRoot)
    {
        installDirectory = "";
        steamRoot = "";

        if (string.IsNullOrWhiteSpace(appId))
        {
            return false;
        }

        var root = FindSteamRoot();
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        steamRoot = root;
        foreach (var library in GetSteamLibraryPaths(root))
        {
            var manifestPath = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(manifestPath);
                var stateFlagsRaw = MatchVdfValue(text, "StateFlags");
                if (!string.IsNullOrWhiteSpace(stateFlagsRaw) &&
                    int.TryParse(stateFlagsRaw, out var stateFlags) &&
                    (stateFlags & 4) == 0)
                {
                    continue;
                }

                var installDir = MatchVdfValue(text, "installdir");
                var commonDir = Path.Combine(library, "steamapps", "common");
                installDirectory = string.IsNullOrWhiteSpace(installDir)
                    ? commonDir
                    : Path.Combine(commonDir, installDir);
                if (!string.IsNullOrWhiteSpace(installDir) && !Directory.Exists(installDirectory))
                {
                    continue;
                }
                return true;
            }
            catch
            {
                // Try the next library
            }
        }

        return false;
    }

    private static string FindSteamBanner(string steamRoot, string appId)
    {
        var appCacheDir = Path.Combine(steamRoot, "appcache", "librarycache", appId);
        if (!Directory.Exists(appCacheDir))
        {
            return "";
        }

        var preferredNames = new[] { "header.jpg", "library_header.jpg", "library_hero.jpg", "library_600x900.jpg" };
        foreach (var fileName in preferredNames)
        {
            var direct = Path.Combine(appCacheDir, fileName);
            if (File.Exists(direct))
            {
                return CacheImageFile(direct, $"steam-{appId}-banner");
            }

            var nested = Directory.EnumerateFiles(appCacheDir, fileName, SearchOption.AllDirectories).FirstOrDefault();
            if (!string.IsNullOrEmpty(nested))
            {
                return CacheImageFile(nested, $"steam-{appId}-banner");
            }
        }

        var anyJpg = Directory.EnumerateFiles(appCacheDir, "*.jpg", SearchOption.AllDirectories)
            .FirstOrDefault(f => !f.EndsWith("_blur.jpg", StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrEmpty(anyJpg) ? CacheImageFile(anyJpg, $"steam-{appId}-banner") : "";
    }

    private static string FindSteamIcon(string steamRoot, string appId, string libraryRoot, string? installDir)
    {
        // 1. Check Desktop .url IconFile
        foreach (var urlFile in EnumerateDesktopFiles("*.url"))
        {
            var info = ParseUrlShortcut(urlFile);
            if (info.Url.Equals($"steam://rungameid/{appId}", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(info.IconFile) &&
                File.Exists(info.IconFile))
            {
                return CacheIconFromFile(info.IconFile, $"steam-{appId}-icon");
            }
        }

        // 2. Check logo.png in librarycache
        var appCacheDir = Path.Combine(steamRoot, "appcache", "librarycache", appId);
        if (Directory.Exists(appCacheDir))
        {
            var logo = Path.Combine(appCacheDir, "logo.png");
            if (File.Exists(logo))
            {
                return CacheImageFile(logo, $"steam-{appId}-logo");
            }
        }

        // 3. Check main executable inside common/<installDir>
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            var commonDir = Path.Combine(libraryRoot, "steamapps", "common", installDir);
            if (Directory.Exists(commonDir))
            {
                var exe = Directory.EnumerateFiles(commonDir, "*.exe", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(exe))
                {
                    return CacheIconFromFile(exe, $"steam-{appId}-icon");
                }
            }
        }

        return "";
    }

    private static ScannedGame? FindTLauncher()
    {
        var candidates = new List<(string Exe, string Icon)>
        {
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "TLauncher.exe"),
             Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "libraries", "minecraft.ico")),
            (@"D:\minecraft\TLauncher.exe", @"D:\minecraft\libraries\minecraft.ico"),
            (@"C:\TLauncher\TLauncher.exe", "")
        };

        foreach (var shortcut in EnumerateDesktopFiles("*.lnk"))
        {
            if (Path.GetFileNameWithoutExtension(shortcut).Contains("TLauncher", StringComparison.OrdinalIgnoreCase))
            {
                var lnk = ResolveShortcut(shortcut);
                if (!string.IsNullOrEmpty(lnk.TargetPath))
                {
                    candidates.Insert(0, (lnk.TargetPath, lnk.IconPath));
                }
            }
        }

        foreach (var (exe, icon) in candidates)
        {
            if (!File.Exists(exe))
            {
                continue;
            }

            var iconSource = File.Exists(icon) ? icon : exe;
            return new ScannedGame(
                Id: "launcher-tlauncher",
                Title: "TLauncher (Minecraft)",
                Category: "Launcherlar",
                Tag: "Minecraft Launcher",
                Description: "Minecraft barcha versiyalari, modlar va serverlar uchun TLauncher.",
                Emblem: "MC",
                Icon: "star",
                AccentColor: "#34d399",
                Gradient: "linear-gradient(135deg, #0f172a 0%, #15803d 60%, #4ade80 125%)",
                ExecutablePath: exe,
                Arguments: "",
                WorkingDirectory: Path.GetDirectoryName(exe) ?? "",
                Source: "TLauncher",
                IconUrl: CacheIconFromFile(iconSource, "launcher-tlauncher"),
                BannerUrl: "",
                IsInstalled: true,
                LaunchType: "launcher");
        }

        return null;
    }

    private static List<ScannedGame> ScanLdPlayer()
    {
        var results = new List<ScannedGame>();
        var candidateDirs = new List<string?>
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\XuanZhi\LDPlayer9", "InstallDir", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\XuanZhi\LDPlayer9", "InstallDir", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\XuanZhi\LDPlayer9", "InstallDir", null) as string,
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\leidian\LDPlayer", "InstallDir", null) as string,
            @"C:\LDPlayer\LDPlayer9",
            @"D:\LDPlayer\LDPlayer9",
            @"C:\LDPlayer\LDPlayer4.0",
            @"D:\LDPlayer\LDPlayer4.0",
            @"C:\XuanZhi\LDPlayer9",
            @"D:\XuanZhi\LDPlayer9"
        };

        foreach (var shortcut in EnumerateDesktopFiles("*.lnk"))
        {
            var lnk = ResolveShortcut(shortcut);
            if (!string.IsNullOrEmpty(lnk.TargetPath) &&
                Path.GetFileName(lnk.TargetPath).Equals("dnplayer.exe", StringComparison.OrdinalIgnoreCase))
            {
                candidateDirs.Insert(0, Path.GetDirectoryName(lnk.TargetPath));
            }
        }

        foreach (var dir in candidateDirs.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (dir is null || !Directory.Exists(dir))
            {
                continue;
            }

            var dnPlayerExe = Path.Combine(dir, "dnplayer.exe");
            if (!File.Exists(dnPlayerExe))
            {
                continue;
            }

            results.Add(new ScannedGame(
                Id: "launcher-ldplayer",
                Title: "LDPlayer",
                Category: "Launcherlar",
                Tag: "Android Emulator",
                Description: "Mobil o'yinlar (PUBG Mobile, Free Fire, Standoff 2) uchun LDPlayer.",
                Emblem: "LDP",
                Icon: "shield",
                AccentColor: "#facc15",
                Gradient: "linear-gradient(135deg, #0f172a 0%, #854d0e 60%, #facc15 125%)",
                ExecutablePath: dnPlayerExe,
                Arguments: "",
                WorkingDirectory: dir,
                Source: "LDPlayer",
                IconUrl: CacheIconFromFile(dnPlayerExe, "launcher-ldplayer"),
                BannerUrl: "",
                IsInstalled: true));
            break;
        }

        return results;
    }

    private static List<ScannedGame> ScanDesktopShortcuts(string? steamRoot)
    {
        var results = new List<ScannedGame>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (lnkPath, fromStartMenu) in EnumerateDesktopAndStartMenuShortcuts("*.lnk"))
        {
            var title = Path.GetFileNameWithoutExtension(lnkPath).Trim();
            if (!IsRelevantGameOrLauncher(title))
            {
                continue;
            }

            var shortcut = ResolveShortcut(lnkPath);
            if (string.IsNullOrWhiteSpace(shortcut.TargetPath) || !File.Exists(shortcut.TargetPath))
            {
                continue;
            }

            var fileName = Path.GetFileName(shortcut.TargetPath);
            // Skip duplicates already discovered by dedicated scanners
            if (fileName.Equals("Steam.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("TLauncher.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("dnplayer.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // The same shortcut usually exists on the Desktop and in the Start Menu.
            var targetKey = $"{shortcut.TargetPath}|{shortcut.Arguments}";
            if (!seenTargets.Add(targetKey))
            {
                continue;
            }

            var isBlueStacksPlayer = fileName.Equals("HD-Player.exe", StringComparison.OrdinalIgnoreCase);
            var source = isBlueStacksPlayer
                ? "BlueStacks"
                : fromStartMenu ? "Start Menu" : "Desktop";

            var iconSource = !string.IsNullOrEmpty(shortcut.IconPath) && File.Exists(shortcut.IconPath)
                ? shortcut.IconPath
                : shortcut.TargetPath;

            var isLauncher = isBlueStacksPlayer ||
                             title.Contains("BlueStacks", StringComparison.OrdinalIgnoreCase) ||
                             title.Contains("Google Play Games", StringComparison.OrdinalIgnoreCase) ||
                             title.Contains("Epic Games", StringComparison.OrdinalIgnoreCase) ||
                             title.Contains("TLauncher", StringComparison.OrdinalIgnoreCase);

            var category = isLauncher ? "Launcherlar" : InferCategory(title, "Arkada");
            var id = $"lnk-{SanitizeId(title)}";

            results.Add(new ScannedGame(
                Id: id,
                Title: title,
                Category: category,
                Tag: isLauncher
                    ? "O'yin platformasi / launcher"
                    : source == "BlueStacks" ? "Android Emulator / O'yin" : "Kompyuter O'yini",
                Description: $"{title} — kompyuterga o'rnatilgan ({source}).",
                Emblem: BuildEmblem(title),
                Icon: InferIconKey(category),
                AccentColor: category == "Shooter / FPS" ? "#f59e0b" : "#22d3ee",
                Gradient: InferGradient(category),
                ExecutablePath: shortcut.TargetPath,
                Arguments: shortcut.Arguments,
                WorkingDirectory: !string.IsNullOrEmpty(shortcut.WorkingDirectory)
                    ? shortcut.WorkingDirectory
                    : Path.GetDirectoryName(shortcut.TargetPath) ?? "",
                Source: source,
                IconUrl: CacheIconFromFile(iconSource, id),
                BannerUrl: "",
                IsInstalled: true));
        }

        // Also check .url Steam shortcuts if Steam root wasn't found via registry
        if (string.IsNullOrEmpty(steamRoot))
        {
            foreach (var urlPath in EnumerateDesktopFiles("*.url"))
            {
                var info = ParseUrlShortcut(urlPath);
                if (!info.Url.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var title = Path.GetFileNameWithoutExtension(urlPath).Trim();
                var category = InferCategory(title, "Arkada");
                var id = $"url-{SanitizeId(title)}";
                var iconUrl = !string.IsNullOrEmpty(info.IconFile) && File.Exists(info.IconFile)
                    ? CacheIconFromFile(info.IconFile, id)
                    : "";

                results.Add(new ScannedGame(
                    Id: id,
                    Title: title,
                    Category: category,
                    Tag: "Steam O'yini",
                    Description: $"{title} — Steam orqali ishga tushadi.",
                    Emblem: BuildEmblem(title),
                    Icon: InferIconKey(category),
                    AccentColor: "#22d3ee",
                    Gradient: InferGradient(category),
                    ExecutablePath: info.Url,
                    Arguments: "",
                    WorkingDirectory: "",
                    Source: "Steam",
                    IconUrl: iconUrl,
                    BannerUrl: "",
                    IsInstalled: true,
                    LaunchType: "steam",
                    SteamAppId: ExtractSteamAppId(info.Url)));
            }
        }

        return results;
    }

    private static List<ScannedGame> LoadTemplateGames(string wwwrootPath)
    {
        var jsonPath = Path.Combine(wwwrootPath, "games.json");
        if (!File.Exists(jsonPath))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<ScannedGame>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var title = GetStr(el, "title");
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var exe = GetStr(el, "executablePath").Trim();
                var arguments = GetStr(el, "arguments");
                var workingDirectory = GetStr(el, "workingDirectory").Trim();
                var launchType = GetStr(el, "launchType").Trim().ToLowerInvariant();
                var steamAppId = GetStr(el, "steamAppId").Trim();

                if (string.IsNullOrEmpty(steamAppId) && exe.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
                {
                    steamAppId = ExtractSteamAppId(exe);
                }

                // Leave LaunchType empty when games.json did not define it, so MergeGames can
                // keep the launch metadata of a real discovered shortcut/game.
                if (!string.IsNullOrEmpty(launchType))
                {
                    launchType = launchType switch
                    {
                        "tlauncher" or "jar" => "launcher",
                        "direct" or "path" => "exe",
                        _ => launchType
                    };
                }
                else if (!string.IsNullOrEmpty(exe) || !string.IsNullOrEmpty(steamAppId))
                {
                    launchType = !string.IsNullOrEmpty(steamAppId) ? "steam"
                        : exe.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? "launcher"
                        : "exe";
                }

                var isInstalled = launchType switch
                {
                    "steam" => !string.IsNullOrEmpty(steamAppId) && TryFindSteamApp(steamAppId, out _, out _),
                    "exe" or "launcher" or "tlauncher" => !string.IsNullOrWhiteSpace(exe) &&
                        File.Exists(Environment.ExpandEnvironmentVariables(exe)),
                    _ => false
                };

                list.Add(new ScannedGame(
                    Id: GetStr(el, "id", SanitizeId(title)),
                    Title: title,
                    Category: GetStr(el, "category", "Arkada"),
                    Tag: GetStr(el, "tag", "Demo O'yin"),
                    Description: GetStr(el, "description", ""),
                    Emblem: GetStr(el, "emblem", BuildEmblem(title)),
                    Icon: GetStr(el, "icon", "crosshair"),
                    AccentColor: GetStr(el, "accentColor", "#22d3ee"),
                    Gradient: GetStr(el, "gradient", InferGradient("Arkada")),
                    ExecutablePath: exe,
                    Arguments: arguments,
                    WorkingDirectory: workingDirectory,
                    Source: string.IsNullOrWhiteSpace(exe) && string.IsNullOrEmpty(steamAppId) ? "Demo" : "Custom",
                    IconUrl: "",
                    BannerUrl: "",
                    IsInstalled: isInstalled,
                    LaunchType: launchType,
                    SteamAppId: steamAppId));
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    private static List<ScannedGame> MergeGames(List<ScannedGame> discovered, List<ScannedGame> templates)
    {
        var merged = new List<ScannedGame>();
        var byTitle = new Dictionary<string, ScannedGame>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in discovered)
        {
            var key = NormalizeTitle(item.Title);
            if (!byTitle.ContainsKey(key))
            {
                byTitle[key] = item;
                merged.Add(item);
            }
        }

        foreach (var tpl in templates)
        {
            var key = NormalizeTitle(tpl.Title);
            if (byTitle.TryGetValue(key, out var existing))
            {
                // Enrich discovered game with curated description/tag/gradient from games.json.
                var idx = merged.IndexOf(existing);

                var templateExe = tpl.ExecutablePath;
                var templateSteamIsExplicit = tpl.LaunchType.Equals("steam", StringComparison.OrdinalIgnoreCase) &&
                                              !string.IsNullOrWhiteSpace(tpl.SteamAppId);
                var templateExeExists = !string.IsNullOrWhiteSpace(templateExe) &&
                    (templateExe.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) ||
                     File.Exists(Environment.ExpandEnvironmentVariables(templateExe)));

                // Never overwrite a real discovered executable with an untested placeholder path
                // from games.json; only take the template target when it is valid or the
                // discovered entry has no usable target of its own.
                var useTemplateTarget = templateSteamIsExplicit || templateExeExists ||
                                        string.IsNullOrWhiteSpace(existing.ExecutablePath) || !existing.IsInstalled;

                merged[idx] = existing with
                {
                    Category = tpl.Category,
                    Tag = tpl.Tag,
                    Description = string.IsNullOrWhiteSpace(tpl.Description) ? existing.Description : tpl.Description,
                    AccentColor = tpl.AccentColor,
                    Gradient = tpl.Gradient,
                    ExecutablePath = useTemplateTarget && !string.IsNullOrWhiteSpace(tpl.ExecutablePath)
                        ? tpl.ExecutablePath
                        : existing.ExecutablePath,
                    Arguments = useTemplateTarget && !string.IsNullOrWhiteSpace(tpl.Arguments)
                        ? tpl.Arguments
                        : existing.Arguments,
                    WorkingDirectory = useTemplateTarget && !string.IsNullOrWhiteSpace(tpl.WorkingDirectory)
                        ? tpl.WorkingDirectory
                        : existing.WorkingDirectory,
                    LaunchType = useTemplateTarget && !string.IsNullOrWhiteSpace(tpl.LaunchType)
                        ? tpl.LaunchType
                        : existing.LaunchType,
                    SteamAppId = useTemplateTarget && !string.IsNullOrWhiteSpace(tpl.SteamAppId)
                        ? tpl.SteamAppId
                        : existing.SteamAppId,
                    IsInstalled = existing.IsInstalled || tpl.IsInstalled
                };
            }
            else if (tpl.IsInstalled)
            {
                // Never show placeholder/demo entries for games that are not installed.
                merged.Add(tpl);
            }
        }

        // Put installed games first, then launchers, alphabetically.
        return merged
            .Where(g => g.IsInstalled)
            .Select(g => string.IsNullOrWhiteSpace(g.LaunchType) ? g with { LaunchType = "exe" } : g)
            .OrderBy(g => g.Category == "Launcherlar" ? 1 : 0)
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string CacheIconFromFile(string sourcePath, string key)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return "";
            }

            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp")
            {
                return CacheImageFile(sourcePath, key);
            }

            var outName = $"{SanitizeId(key)}_{HashShort(sourcePath)}.png";
            var outPath = Path.Combine(IconsCacheDirectory, outName);

            if (!File.Exists(outPath))
            {
                if (ext == ".ico")
                {
                    using var ico = new Icon(sourcePath, 64, 64);
                    using var bmp = ico.ToBitmap();
                    bmp.Save(outPath, ImageFormat.Png);
                }
                else
                {
                    using var ico = Icon.ExtractAssociatedIcon(sourcePath);
                    if (ico is null)
                    {
                        return "";
                    }
                    using var bmp = ico.ToBitmap();
                    bmp.Save(outPath, ImageFormat.Png);
                }
            }

            return $"{IconsOrigin}{outName}";
        }
        catch
        {
            return "";
        }
    }

    private static string CacheImageFile(string sourcePath, string key)
    {
        try
        {
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            var outName = $"{SanitizeId(key)}_{HashShort(sourcePath)}{ext}";
            var outPath = Path.Combine(IconsCacheDirectory, outName);

            if (!File.Exists(outPath))
            {
                File.Copy(sourcePath, outPath, overwrite: true);
            }

            return $"{IconsOrigin}{outName}";
        }
        catch
        {
            return "";
        }
    }

    private static IEnumerable<string> EnumerateDesktopFiles(string pattern)
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };

        foreach (var dir in dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var file in Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly))
            {
                yield return file;
            }
        }
    }

    private static IEnumerable<(string Path, bool FromStartMenu)> EnumerateDesktopAndStartMenuShortcuts(string pattern)
    {
        foreach (var desktopFile in EnumerateDesktopFiles(pattern))
        {
            yield return (desktopFile, false);
        }

        var startMenuRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        };

        foreach (var root in startMenuRoots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var programs = Path.Combine(root, "Programs");
            if (!Directory.Exists(programs))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(programs, pattern, SearchOption.AllDirectories).ToList();
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (file.Contains(@"\Startup\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                yield return (file, true);
            }
        }
    }

    private static bool IsRelevantGameOrLauncher(string title)
    {
        if (ExcludedToolKeywords.Any(kw => title.Contains(kw, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (title.Contains("Manager", StringComparison.OrdinalIgnoreCase) &&
            !title.Contains("BlueStacks", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return KnownLauncherOrGameKeywords.Any(kw => title.Contains(kw, StringComparison.OrdinalIgnoreCase));
    }

    private static string InferCategory(string title, string fallback)
    {
        if (title.Contains("Counter-Strike", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("CS2", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Valorant", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Bloodstrike", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Standoff", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("PUBG", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Apex", StringComparison.OrdinalIgnoreCase))
        {
            return "Shooter / FPS";
        }

        if (title.Contains("Forza", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Need For Speed", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Racing", StringComparison.OrdinalIgnoreCase))
        {
            return "Poyga";
        }

        return fallback;
    }

    private static string InferIconKey(string category) => category switch
    {
        "Shooter / FPS" => "crosshair",
        "Poyga" => "gauge",
        "Launcherlar" => "shield",
        _ => "star"
    };

    private static string InferGradient(string category) => category switch
    {
        "Shooter / FPS" => "linear-gradient(135deg, #0f172a 0%, #0369a1 55%, #f59e0b 125%)",
        "Poyga" => "linear-gradient(135deg, #0f172a 0%, #1d4ed8 60%, #22d3ee 125%)",
        "Launcherlar" => "linear-gradient(135deg, #0f172a 0%, #155e75 60%, #10b981 125%)",
        _ => "linear-gradient(135deg, #0f172a 0%, #047857 60%, #34d399 125%)"
    };

    private static string BuildEmblem(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1)
        {
            return words[0][..Math.Min(4, words[0].Length)].ToUpperInvariant();
        }
        return string.Concat(words.Take(3).Select(w => char.ToUpperInvariant(w[0])));
    }

    private static string NormalizeTitle(string title)
    {
        return new string(title.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    private static string SanitizeId(string input)
    {
        var sb = new StringBuilder();
        foreach (var ch in input.ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        }
        return sb.ToString().Trim('-');
    }

    private static string HashShort(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
    }

    private static string MatchVdfValue(string text, string key)
    {
        var match = Regex.Match(text, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : "";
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

    private static string ExtractSteamAppId(string urlOrPath)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            return "";
        }

        var match = Regex.Match(urlOrPath, @"(?:rungameid/|applaunch\s+)(\d+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static (string Url, string IconFile) ParseUrlShortcut(string urlPath)
    {
        var url = "";
        var icon = "";
        try
        {
            foreach (var line in File.ReadLines(urlPath))
            {
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    url = line[4..].Trim();
                }
                else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                {
                    icon = line[9..].Trim();
                }
            }
        }
        catch
        {
            // Ignore
        }
        return (url, icon);
    }

    private static (string TargetPath, string Arguments, string WorkingDirectory, string IconPath) ResolveShortcut(string lnkPath)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);

            var sbTarget = new StringBuilder(520);
            link.GetPath(sbTarget, sbTarget.Capacity, IntPtr.Zero, 0);

            var sbArgs = new StringBuilder(1024);
            link.GetArguments(sbArgs, sbArgs.Capacity);

            var sbWork = new StringBuilder(520);
            link.GetWorkingDirectory(sbWork, sbWork.Capacity);

            var sbIcon = new StringBuilder(520);
            link.GetIconLocation(sbIcon, sbIcon.Capacity, out _);

            return (
                Environment.ExpandEnvironmentVariables(sbTarget.ToString().Trim()),
                sbArgs.ToString().Trim(),
                Environment.ExpandEnvironmentVariables(sbWork.ToString().Trim()),
                Environment.ExpandEnvironmentVariables(sbIcon.ToString().Trim()));
        }
        catch
        {
            return ("", "", "", "");
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
