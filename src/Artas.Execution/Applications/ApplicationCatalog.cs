using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Artas.Core.Paths;
using Artas.Core.Tools;
using Microsoft.Win32;

namespace Artas.Execution.Applications;

public sealed class ApplicationCatalog : IDisposable
{
    private const int MaxEntries = 1500;
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _indexFilePath;
    private readonly JsonObject _settings;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private List<InstalledApplication>? _entries;

    public ApplicationCatalog(string indexFilePath, JsonObject settings)
    {
        _indexFilePath = Path.GetFullPath(indexFilePath);
        _settings = settings;
    }

    public string IndexFilePath => _indexFilePath;

    public IReadOnlyList<InstalledApplication> Entries
    {
        get
        {
            lock (_sync)
            {
                return (_entries ?? LoadIndex()).ToArray();
            }
        }
    }

    public async Task<ApplicationScanResult> RescanAsync(IDesktopLauncher launcher, CancellationToken cancellationToken)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RescanCoreAsync(launcher, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async Task<ApplicationScanResult> RescanCoreAsync(IDesktopLauncher launcher, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ApplicationScanResult(false, 0, 0, "Application indexing is implemented for Windows Start Menu, App Paths, Store and game launcher entries.");
        }

        var entries = new List<InstalledApplication>();
        var scannedFiles = 0;
        var windowsScan = ScanWindowsApplications(cancellationToken);
        entries.AddRange(windowsScan.Entries);
        scannedFiles += windowsScan.ScannedFiles;

        entries.AddRange(ScanCustomDirectories(cancellationToken));
        var deduplicated = Deduplicate(entries);
        var persistError = await PersistAsync(deduplicated, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            _entries = deduplicated;
        }

        return persistError is null
            ? new ApplicationScanResult(true, deduplicated.Count, scannedFiles, null)
            : new ApplicationScanResult(false, deduplicated.Count, scannedFiles, persistError);
    }

    public void Dispose()
    {
        _scanGate.Dispose();
    }

    public ApplicationResolution Resolve(string query, IDesktopLauncher launcher)
    {
        ApplicationResolution firstAmbiguous = ApplicationResolution.Missing();
        foreach (var candidate in QueryCandidates(query))
        {
            var resolution = ResolveNormalized(candidate, launcher);
            if (resolution.Entry is not null || resolution.DirectExecutable is not null)
            {
                return resolution;
            }

            if (resolution.Candidates.Count != 0 && firstAmbiguous.Candidates.Count == 0)
            {
                firstAmbiguous = resolution;
            }
        }

        return firstAmbiguous.Candidates.Count == 0 ? ApplicationResolution.Missing() : firstAmbiguous;
    }

    private ApplicationResolution ResolveNormalized(string normalized, IDesktopLauncher launcher)
    {
        var entries = Entries;
        if (normalized.Length == 0)
        {
            return ApplicationResolution.Missing();
        }

        var exact = entries.FirstOrDefault(entry => Normalize(entry.Name) == normalized);
        if (exact is not null)
        {
            return ApplicationResolution.Found(exact);
        }

        var scored = entries.Select(entry => (Entry: entry, Score: Score(normalized, entry.Name)))
            .Where(item => item.Score >= 82)
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray();
        if (scored.Length == 0)
        {
            var direct = launcher.ResolveApplication(normalized);
            return direct is null ? ApplicationResolution.Missing() : ApplicationResolution.Direct(direct);
        }

        if (scored.Length > 1 && scored[0].Score - scored[1].Score < 12)
        {
            return ApplicationResolution.Ambiguous(scored.Where(item => scored[0].Score - item.Score < 12).Select(item => item.Entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray());
        }

        return ApplicationResolution.Found(scored[0].Entry);
    }

    internal static IReadOnlyList<string> QueryCandidates(string query)
    {
        var normalized = Normalize(query);
        if (normalized.Length == 0)
        {
            return [];
        }

        var candidates = new List<string> { normalized };
        var lookupForms = new List<string>();
        foreach (var lookupForm in InflectionLookupForms(normalized))
        {
            if (!lookupForms.Contains(lookupForm, StringComparer.Ordinal))
            {
                lookupForms.Add(lookupForm);
            }

            var transliterated = TransliterateRussian(lookupForm);
            if (transliterated.Length == 0 || string.Equals(transliterated, lookupForm, StringComparison.Ordinal))
            {
                continue;
            }

            candidates.Add(transliterated);
            if (!lookupForms.Contains(transliterated, StringComparer.Ordinal))
            {
                lookupForms.Add(transliterated);
            }
        }

        foreach (var alias in CommonRussianAliases)
        {
            if (lookupForms.Contains(Normalize(alias.Key), StringComparer.Ordinal))
            {
                candidates.AddRange(alias.Value.Select(Normalize).Where(item => item.Length != 0));
            }
        }

        if ((normalized is "браузер" or "браузера" or "browser") && OperatingSystem.IsWindows())
        {
            var defaultBrowser = WindowsDefaultBrowserCandidates().Select(Normalize).Where(item => item.Length != 0).ToArray();
            candidates.Remove(normalized);
            if (defaultBrowser.Length != 0)
            {
                candidates.InsertRange(0, defaultBrowser);
            }
        }

        return candidates.Distinct(StringComparer.Ordinal).Take(9).ToArray();
    }

    private static IEnumerable<string> InflectionLookupForms(string normalized)
    {
        yield return normalized;
        if (normalized.Length > 4 && normalized[^1] is 'а' or 'у' or 'е' or 'и' or 'ю' or 'я')
        {
            yield return normalized[..^1];
        }
    }

    internal static string TransliterateRussian(string value)
    {
        var builder = new StringBuilder(value.Length * 2);
        foreach (var character in value)
        {
            var transliterated = character switch
            {
                'а' => "a",
                'б' => "b",
                'в' => "v",
                'г' => "g",
                'д' => "d",
                'е' => "e",
                'ё' => "yo",
                'ж' => "zh",
                'з' => "z",
                'и' => "i",
                'й' => "y",
                'к' => "k",
                'л' => "l",
                'м' => "m",
                'н' => "n",
                'о' => "o",
                'п' => "p",
                'р' => "r",
                'с' => "s",
                'т' => "t",
                'у' => "u",
                'ф' => "f",
                'х' => "kh",
                'ц' => "ts",
                'ч' => "ch",
                'ш' => "sh",
                'щ' => "sch",
                'ъ' => string.Empty,
                'ы' => "y",
                'ь' => string.Empty,
                'э' => "e",
                'ю' => "yu",
                'я' => "ya",
                _ => character.ToString(),
            };
            builder.Append(transliterated);
        }

        return builder.ToString();
    }

    private static readonly Dictionary<string, string[]> CommonRussianAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["хром"] = ["Google Chrome", "chrome"],
        ["гугл хром"] = ["Google Chrome", "chrome"],
        ["хрома"] = ["Google Chrome", "chrome"],
        ["браузер хром"] = ["Google Chrome", "chrome"],
        ["браузер"] = ["Google Chrome", "chrome", "Microsoft Edge", "msedge", "Firefox", "Opera", "Yandex Browser", "Brave"],
        ["браузера"] = ["Google Chrome", "chrome", "Microsoft Edge", "msedge", "Firefox", "Opera", "Yandex Browser", "Brave"],
        ["browser"] = ["Google Chrome", "chrome", "Microsoft Edge", "msedge", "Firefox", "Opera", "Yandex Browser", "Brave"],
        ["блокнот"] = ["notepad"],
        ["калькулятор"] = ["calculator", "calc"],
        ["проводник"] = ["explorer"],
        ["панель управления"] = ["control"],
        ["командная строка"] = ["cmd"],
        ["командную строку"] = ["cmd"],
        ["cmd"] = ["cmd"],
        ["powershell"] = ["powershell"],
        ["повершелл"] = ["powershell"],
        ["реестр"] = ["regedit"],
        ["конфигурация системы"] = ["msconfig"],
        ["настройки"] = ["Настройки Windows"],
        ["настройки виндовс"] = ["Настройки Windows"],
        ["параметры виндовс"] = ["Настройки Windows"],
        ["настройки windows"] = ["Настройки Windows"],
        ["параметры"] = ["Настройки Windows"],
        ["корзина"] = ["Корзина"],
        ["корзину"] = ["Корзина"],
        ["корзины"] = ["Корзина"],
        ["recycle bin"] = ["Корзина"],
        ["диспетчер задач"] = ["Task Manager", "taskmgr"],
        ["пэйнт"] = ["paint", "mspaint"],
        ["пейнт"] = ["paint", "mspaint"],
        ["paint"] = ["mspaint"],
        ["кс"] = ["Counter-Strike 2", "Counter-Strike Global Offensive", "cs2", "csgo"],
        ["cs"] = ["Counter-Strike 2", "Counter-Strike Global Offensive", "cs2", "csgo"],
        ["cs2"] = ["Counter-Strike 2"],
        ["кс 2"] = ["Counter-Strike 2"],
        ["кс2"] = ["Counter-Strike 2"],
        ["csgo"] = ["Counter-Strike Global Offensive"],
        ["кс го"] = ["Counter-Strike 2", "Counter-Strike Global Offensive", "cs2", "csgo"],
        ["ксго"] = ["Counter-Strike 2", "Counter-Strike Global Offensive", "cs2", "csgo"],
        ["дота"] = ["Dota 2"],
        ["доту"] = ["Dota 2"],
        ["доты"] = ["Dota 2"],
        ["дота 2"] = ["Dota 2"],
        ["dota"] = ["Dota 2"],
        ["dota2"] = ["Dota 2"],
        ["фортнайт"] = ["Fortnite"],
        ["майнкрафт"] = ["Minecraft", "Minecraft Launcher"],
        ["minecraft"] = ["Minecraft", "Minecraft Launcher"],
        ["гта"] = ["Grand Theft Auto V", "GTA V"],
        ["gta"] = ["Grand Theft Auto V", "GTA V"],
        ["баттл нет"] = ["Battle.net"],
        ["батлнет"] = ["Battle.net"],
        ["роблокс"] = ["Roblox"],
        ["roblox"] = ["Roblox"],
        ["террорию"] = ["Terraria"],
        ["террория"] = ["Terraria"],
        ["терарию"] = ["Terraria"],
        ["террария"] = ["Terraria"],
        ["террарию"] = ["Terraria"],
        ["террарии"] = ["Terraria"],
        ["terraria"] = ["Terraria"],
        ["steam"] = ["Steam"],
        ["стим"] = ["Steam"],
        ["стима"] = ["Steam"],
        ["epic games"] = ["Epic Games Launcher"],
        ["epic"] = ["Epic Games Launcher"],
        ["ведьмак"] = ["The Witcher 3", "The Witcher 3: Wild Hunt"],
        ["witcher"] = ["The Witcher 3", "The Witcher 3: Wild Hunt"],
        ["киберпанк"] = ["Cyberpunk 2077"],
        ["cyberpunk"] = ["Cyberpunk 2077"],
        ["валорант"] = ["VALORANT"],
        ["valorant"] = ["VALORANT"],
        ["riot"] = ["Riot Client"],
        ["риот"] = ["Riot Client"],
        ["лига легенд"] = ["League of Legends"],
        ["лол"] = ["League of Legends"],
        ["lol"] = ["League of Legends"],
        ["ворд"] = ["Word", "Microsoft Word", "WINWORD"],
        ["word"] = ["Word", "Microsoft Word", "WINWORD"],
        ["эксель"] = ["Excel", "Microsoft Excel", "EXCEL"],
        ["excel"] = ["Excel", "Microsoft Excel", "EXCEL"],
        ["пауэрпоинт"] = ["PowerPoint", "Microsoft PowerPoint", "POWERPNT"],
        ["поверпоинт"] = ["PowerPoint", "Microsoft PowerPoint", "POWERPNT"],
        ["powerpoint"] = ["PowerPoint", "Microsoft PowerPoint", "POWERPNT"],
        ["телеграм"] = ["Telegram", "Telegram Desktop"],
        ["телега"] = ["Telegram", "Telegram Desktop"],
        ["телеграма"] = ["Telegram", "Telegram Desktop"],
        ["telegram"] = ["Telegram", "Telegram Desktop"],
        ["спотифай"] = ["Spotify"],
        ["spotify"] = ["Spotify"],
        ["дискорд"] = ["Discord"],
        ["дискорда"] = ["Discord"],
        ["discord"] = ["Discord"],
        ["опера"] = ["Opera", "Opera Browser"],
        ["opera"] = ["Opera", "Opera Browser"],
        ["брейв"] = ["Brave", "Brave Browser"],
        ["brave"] = ["Brave", "Brave Browser"],
        ["яндекс браузер"] = ["Yandex", "Yandex Browser"],
        ["yandex browser"] = ["Yandex", "Yandex Browser"],
    };

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> WindowsDefaultBrowserCandidates()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice", writable: false);
            var progId = key?.GetValue("ProgId") as string;
            return progId switch
            {
                "ChromeHTML" => ["Google Chrome", "chrome"],
                "MSEdgeHTM" => ["Microsoft Edge", "msedge"],
                "FirefoxURL" => ["Firefox"],
                "OperaStable" => ["Opera", "Opera Browser"],
                "YandexBrowser" => ["Yandex", "Yandex Browser"],
                "BraveHTML" => ["Brave", "Brave Browser"],
                _ => [],
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    internal static bool TryCreateLaunchPlan(InstalledApplication entry, out ApplicationLaunchPlan plan, out string error)
    {
        plan = new ApplicationLaunchPlan(entry.Name, string.Empty, [], null, entry.Source, string.Empty, false, true);
        error = string.Empty;
        if (entry.Target.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase))
        {
            error = "Desktop entries are not supported by the Windows application launcher";
            return false;
        }

        var launchExecutable = entry.TrustedLauncherPath ?? entry.Target;
        if (!Path.IsPathFullyQualified(launchExecutable) || !File.Exists(launchExecutable) || (File.GetAttributes(launchExecutable) & FileAttributes.ReparsePoint) != 0)
        {
            error = "indexed application executable is missing or unsafe";
            return false;
        }

        var state = FileState(launchExecutable);
        var arguments = entry.TrustedLaunchArguments ?? [];
        plan = new ApplicationLaunchPlan(entry.Name, launchExecutable, arguments, null, entry.Source, state, false, false, entry.TrustedLaunchArguments is not null, entry.TrustedLauncherPath is not null);
        return true;
    }

    internal static bool TryCreateDirectLaunchPlan(string executable, out ApplicationLaunchPlan plan)
    {
        plan = new ApplicationLaunchPlan(Path.GetFileNameWithoutExtension(executable), executable, [], null, "path", FileState(executable), false, false);
        return true;
    }

    private List<InstalledApplication> ScanCustomDirectories(CancellationToken cancellationToken)
    {
        var result = new List<InstalledApplication>();
        var configuredDirectories = _settings.TryGetPropertyValue("game_dirs", out var node) && node is JsonArray directories
            ? directories.OfType<JsonValue>().Select(value => value.GetValue<string>()).Where(value => !string.IsNullOrWhiteSpace(value)).ToList()
            : [];
        if (OperatingSystem.IsWindows())
        {
            configuredDirectories.AddRange([@"C:\Games", @"D:\Games", @"E:\Games"]);
        }

        foreach (var item in configuredDirectories.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Take(23))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string root;
            try
            {
                root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(item.Trim()));
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (!SafeDirectory(root))
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(root).Take(100).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SafeDirectory(child))
                {
                    continue;
                }

                string? executable = null;
                long size = -1;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(child).Take(100))
                    {
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || !File.Exists(file))
                        {
                            continue;
                        }

                        var isExecutable = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".com", StringComparison.OrdinalIgnoreCase);
                        if (!isExecutable || IsProbablyInstallerOrUninstaller(file))
                        {
                            continue;
                        }

                        var info = new FileInfo(file);
                        var candidateScore = info.Length + (Path.GetFileNameWithoutExtension(file).Equals(Path.GetFileName(child), StringComparison.OrdinalIgnoreCase) ? long.MaxValue / 4 : 0);
                        if (candidateScore > size)
                        {
                            executable = file;
                            size = candidateScore;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (executable is not null)
                {
                    result.Add(new InstalledApplication(Path.GetFileName(child), executable, "custom", "game"));
                }
            }
        }

        return result;
    }

    private static bool IsProbablyInstallerOrUninstaller(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("unins", StringComparison.OrdinalIgnoreCase)
            || name.Contains("setup", StringComparison.OrdinalIgnoreCase)
            || name.Contains("installer", StringComparison.OrdinalIgnoreCase)
            || name.Contains("redist", StringComparison.OrdinalIgnoreCase)
            || name.Contains("crashhandler", StringComparison.OrdinalIgnoreCase)
            || name.Contains("reporter", StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static (List<InstalledApplication> Entries, int ScannedFiles) ScanWindowsApplications(CancellationToken cancellationToken)
    {
        var entries = new List<InstalledApplication>();
        var scanned = 0;
        foreach (var root in WindowsStartMenuDirectories())
        {
            foreach (var shortcut in EnumerateFilesBounded(root, "*.lnk", 3, 400, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanned++;
                var name = Path.GetFileNameWithoutExtension(shortcut);
                if (name.Length != 0 && File.Exists(shortcut) && !IsProbablyInstallerOrUninstaller(shortcut))
                {
                    entries.Add(new InstalledApplication(name, shortcut, "windows-start-menu", "app"));
                }

                if (entries.Count >= MaxEntries)
                {
                    break;
                }
            }
        }

        foreach (var root in WindowsDesktopDirectories())
        {
            if (!SafeDirectory(root))
            {
                continue;
            }

            IEnumerable<string> shortcuts;
            try
            {
                shortcuts = Directory.EnumerateFiles(root, "*.lnk", SearchOption.TopDirectoryOnly).Take(150).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var shortcut in shortcuts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanned++;
                var name = Path.GetFileNameWithoutExtension(shortcut);
                if (name.Length != 0 && !IsProbablyInstallerOrUninstaller(shortcut))
                {
                    entries.Add(new InstalledApplication(name, shortcut, "user-desktop", "app"));
                }
            }

            IEnumerable<string> portableExecutables;
            try
            {
                portableExecutables = Directory.EnumerateFiles(root, "*.exe", SearchOption.TopDirectoryOnly).Take(80).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var executable in portableExecutables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scanned++;
                var name = Path.GetFileNameWithoutExtension(executable);
                if (name.Length != 0 && !IsProbablyInstallerOrUninstaller(executable) && (File.GetAttributes(executable) & FileAttributes.ReparsePoint) == 0)
                {
                    entries.Add(new InstalledApplication(name, executable, "user-desktop", "app"));
                }
            }
        }

        scanned += ScanWindowsAppPaths(entries, cancellationToken);
        ScanSteamGames(entries, cancellationToken);
        ScanEpicGames(entries, cancellationToken);
        ScanGogGames(entries, cancellationToken);
        ScanRiotGames(entries, cancellationToken);
        ScanBattleNetAndRoblox(entries, cancellationToken);
        ScanWindowsBuiltInUtilities(entries, cancellationToken);
        ScanWindowsStoreApps(entries, cancellationToken);
        return (entries, scanned);
    }

    [SupportedOSPlatform("windows")]
    private static void ScanRiotGames(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var client = @"C:\Riot Games\Riot Client\RiotClientServices.exe";
        if (!File.Exists(client) || (File.GetAttributes(client) & FileAttributes.ReparsePoint) != 0)
        {
            return;
        }

        entries.Add(new InstalledApplication("Riot Client", client, "riot-client", "app"));
        if (Directory.Exists(@"C:\Riot Games\VALORANT"))
        {
            entries.Add(new InstalledApplication("VALORANT", client, "riot-library", "game", ["--launch-product=valorant", "--launch-patchline=live"], client));
        }

        if (Directory.Exists(@"C:\Riot Games\League of Legends"))
        {
            entries.Add(new InstalledApplication("League of Legends", client, "riot-library", "game", ["--launch-product=league_of_legends", "--launch-patchline=live"], client));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanBattleNetAndRoblox(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var battleNet in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Battle.net", "Battle.net Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Battle.net", "Battle.net.exe"),
        })
        {
            if (File.Exists(battleNet) && (File.GetAttributes(battleNet) & FileAttributes.ReparsePoint) == 0)
            {
                entries.Add(new InstalledApplication("Battle.net", battleNet, "windows-game-paths", "game"));
                break;
            }
        }

        var versions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions");
        if (!SafeDirectory(versions))
        {
            return;
        }

        try
        {
            var executable = Directory.EnumerateDirectories(versions)
                .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .Select(path => Path.Combine(path, "RobloxPlayerBeta.exe"))
                .Where(path => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (executable is not null)
            {
                entries.Add(new InstalledApplication("Roblox", executable, "windows-game-paths", "game"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanWindowsBuiltInUtilities(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windowsDirectory))
        {
            return;
        }

        var system32 = Path.Combine(windowsDirectory, "System32");
        var explorer = Path.Combine(windowsDirectory, "explorer.exe");
        void AddFile(string displayName, string executable)
        {
            if (File.Exists(executable) && (File.GetAttributes(executable) & FileAttributes.ReparsePoint) == 0)
            {
                entries.Add(new InstalledApplication(displayName, executable, "windows-builtin", "app"));
            }
        }

        AddFile("explorer", explorer);
        AddFile("notepad", Path.Combine(system32, "notepad.exe"));
        AddFile("Task Manager", Path.Combine(system32, "Taskmgr.exe"));
        AddFile("mspaint", Path.Combine(system32, "mspaint.exe"));
        AddFile("calc", Path.Combine(system32, "calc.exe"));
        AddFile("cmd", Path.Combine(system32, "cmd.exe"));
        AddFile("powershell", Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe"));
        AddFile("control", Path.Combine(system32, "control.exe"));
        AddFile("regedit", Path.Combine(system32, "regedit.exe"));
        AddFile("msconfig", Path.Combine(system32, "msconfig.exe"));
        if (File.Exists(explorer) && (File.GetAttributes(explorer) & FileAttributes.ReparsePoint) == 0)
        {
            entries.Add(new InstalledApplication("Настройки Windows", explorer, "windows-builtin", "app", ["ms-settings:"], explorer));
            entries.Add(new InstalledApplication("Корзина", explorer, "windows-builtin", "app", ["shell:RecycleBinFolder"], explorer));
        }
    }

    private static IEnumerable<string> WindowsStartMenuDirectories()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        if (!string.IsNullOrWhiteSpace(programData))
        {
            yield return programData;
        }

        var userStartMenu = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        if (!string.IsNullOrWhiteSpace(userStartMenu))
        {
            yield return userStartMenu;
        }
    }

    private static IEnumerable<string> WindowsDesktopDirectories()
    {
        var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(userDesktop))
        {
            yield return userDesktop;
        }

        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (!string.IsNullOrWhiteSpace(commonDesktop) && !string.Equals(commonDesktop, userDesktop, StringComparison.OrdinalIgnoreCase))
        {
            yield return commonDesktop;
        }
    }

    private static IEnumerable<string> EnumerateFilesBounded(string root, string pattern, int maxDepth, int maxFiles, CancellationToken cancellationToken)
    {
        if (!SafeDirectory(root))
        {
            yield break;
        }

        var pending = new Stack<(string Directory, int Depth)>();
        pending.Push((root, 0));
        var yielded = 0;
        while (pending.Count != 0 && yielded < maxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = pending.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly).Take(maxFiles - yielded).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yielded++;
                yield return file;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(directory).Take(100).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                if (SafeDirectory(child))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanSteamGames(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var steamRoot = FindSteamRoot();
        if (steamRoot is null)
        {
            return;
        }

        foreach (var library in SteamLibraryRoots(steamRoot).Take(8))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var manifestDirectory = Path.Combine(library, "steamapps");
            if (!SafeDirectory(manifestDirectory))
            {
                continue;
            }

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(manifestDirectory, "appmanifest_*.acf", SearchOption.TopDirectoryOnly).Take(120).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var manifest in manifests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Count >= MaxEntries || !TryReadSteamManifest(manifest, out var name, out var installDirectory, out var applicationId))
                {
                    continue;
                }

                var gameDirectory = Path.Combine(manifestDirectory, "common", installDirectory);
                var executable = FindBestGameExecutable(gameDirectory, name, cancellationToken);
                var steamExecutable = Path.Combine(steamRoot, "steam.exe");
                entries.Add(new InstalledApplication(name, executable ?? steamExecutable, "steam-library", "game", ["-applaunch", applicationId], steamExecutable));
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? FindSteamRoot()
    {
        try
        {
            var configured = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", writable: false)?.GetValue("SteamPath")?.ToString();
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Replace('/', '\\')));
                if (SafeDirectory(expanded) && File.Exists(Path.Combine(expanded, "steam.exe")))
                {
                    return expanded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var fallback = Path.Combine(programFilesX86, "Steam");
        return SafeDirectory(fallback) && File.Exists(Path.Combine(fallback, "steam.exe")) ? fallback : null;
    }

    private static IEnumerable<string> SteamLibraryRoots(string steamRoot)
    {
        yield return steamRoot;
        var libraryFile = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFile))
        {
            yield break;
        }

        string[] lines;
        try
        {
            lines = File.ReadLines(libraryFile).Take(200).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var line in lines)
        {
            if (VdfValue(line, "path") is { } path)
            {
                var expanded = Path.GetFullPath(path.Replace("\\\\", "\\", StringComparison.Ordinal));
                if (!string.Equals(expanded, steamRoot, TrustedRoot.PathComparison) && SafeDirectory(expanded))
                {
                    yield return expanded;
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanEpicGames(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData))
        {
            return;
        }

        var manifestDirectory = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!SafeDirectory(manifestDirectory))
        {
            return;
        }

        IEnumerable<string> manifests;
        try
        {
            manifests = Directory.EnumerateFiles(manifestDirectory, "*.item", SearchOption.TopDirectoryOnly).Take(120).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var manifest in manifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaxEntries || !TryReadEpicManifestDetails(manifest, out var name, out var executable, out var launchUri))
            {
                continue;
            }

            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorer = Path.Combine(systemRoot, "explorer.exe");
            if (launchUri is not null && File.Exists(explorer))
            {
                entries.Add(new InstalledApplication(name, executable, "epic-library", "game", [launchUri], explorer));
                continue;
            }

            entries.Add(new InstalledApplication(name, executable, "epic-library", "game"));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanGogGames(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var keyPath in new[] { @"SOFTWARE\GOG.com\Games", @"SOFTWARE\WOW6432Node\GOG.com\Games" })
        {
            RegistryKey? root = null;
            try
            {
                root = Registry.LocalMachine.OpenSubKey(keyPath, writable: false);
                if (root is null)
                {
                    continue;
                }

                foreach (var gameId in root.GetSubKeyNames().Take(300))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entries.Count >= MaxEntries)
                    {
                        return;
                    }

                    try
                    {
                        using var game = root.OpenSubKey(gameId, writable: false);
                        if (game is null || !string.IsNullOrWhiteSpace(game.GetValue("dependsOn")?.ToString()))
                        {
                            continue;
                        }

                        var name = game.GetValue("gameName")?.ToString()?.Trim();
                        var installPath = Environment.ExpandEnvironmentVariables(game.GetValue("path")?.ToString()?.Trim() ?? string.Empty);
                        var executable = Environment.ExpandEnvironmentVariables(game.GetValue("exe")?.ToString()?.Trim() ?? string.Empty);
                        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || name.Any(char.IsControl)
                            || string.IsNullOrWhiteSpace(installPath) || string.IsNullOrWhiteSpace(executable)
                            || installPath.Any(char.IsControl) || executable.Any(char.IsControl))
                        {
                            continue;
                        }

                        var installRoot = Path.GetFullPath(installPath);
                        var candidate = Path.GetFullPath(executable);
                        var relative = Path.GetRelativePath(installRoot, candidate);
                        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
                            || !candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate)
                            || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 || IsProbablyInstallerOrUninstaller(candidate))
                        {
                            continue;
                        }

                        entries.Add(new InstalledApplication(name, candidate, "gog-library", "game"));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            {
            }
            finally
            {
                root?.Dispose();
            }
        }
    }

    internal static bool TryReadEpicManifest(string manifest, out string name, out string executable) =>
        TryReadEpicManifestDetails(manifest, out name, out executable, out _);

    internal static bool TryReadEpicManifestDetails(string manifest, out string name, out string executable, out string? launchUri)
    {
        name = string.Empty;
        executable = string.Empty;
        launchUri = null;
        try
        {
            if (!File.Exists(manifest) || (File.GetAttributes(manifest) & FileAttributes.ReparsePoint) != 0 || new FileInfo(manifest).Length > 1024 * 1024)
            {
                return false;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            var root = document.RootElement;
            var displayName = root.TryGetProperty("DisplayName", out var display) && display.ValueKind == JsonValueKind.String ? display.GetString()?.Trim() : null;
            var installLocation = root.TryGetProperty("InstallLocation", out var install) && install.ValueKind == JsonValueKind.String ? install.GetString()?.Trim() : null;
            var launchExecutable = root.TryGetProperty("LaunchExecutable", out var launch) && launch.ValueKind == JsonValueKind.String ? launch.GetString()?.Trim() : null;
            var applicationName = EpicValue(root, "AppName");
            var catalogNamespace = EpicValue(root, "CatalogNamespace");
            var catalogItem = EpicValue(root, "CatalogItemId");
            if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 160 || displayName.Any(char.IsControl)
                || string.IsNullOrWhiteSpace(installLocation) || string.IsNullOrWhiteSpace(launchExecutable)
                || installLocation.Any(char.IsControl) || launchExecutable.Any(char.IsControl))
            {
                return false;
            }

            var installRoot = Path.GetFullPath(Environment.ExpandEnvironmentVariables(installLocation));
            var launchPath = Environment.ExpandEnvironmentVariables(launchExecutable);
            var candidate = Path.GetFullPath(Path.IsPathRooted(launchPath) ? launchPath : Path.Combine(installRoot, launchPath));
            if (!IsInside(installRoot, candidate) || !candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(candidate) || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0
                || IsProbablyInstallerOrUninstaller(candidate))
            {
                return false;
            }

            name = displayName;
            executable = candidate;
            if (applicationName is not null)
            {
                launchUri = catalogNamespace is not null && catalogItem is not null
                    ? "com.epicgames.launcher://apps/" + Uri.EscapeDataString(catalogNamespace) + "%3A" + Uri.EscapeDataString(catalogItem) + "%3A" + Uri.EscapeDataString(applicationName) + "?action=launch&silent=true"
                    : "com.epicgames.launcher://apps/" + Uri.EscapeDataString(applicationName) + "?action=launch&silent=true";
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }

        static bool IsInside(string directory, string candidate)
        {
            var relative = Path.GetRelativePath(directory, candidate);
            return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
        }
    }

    private static string? EpicValue(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(text) || text.Length > 160 || text.Any(char.IsControl) ? null : text;
    }

    internal static string? VdfValue(string line, string key)
    {
        var keyText = "\"" + key + "\"";
        var keyIndex = line.IndexOf(keyText, StringComparison.OrdinalIgnoreCase);
        if (keyIndex < 0)
        {
            return null;
        }

        var firstQuote = line.IndexOf('"', keyIndex + keyText.Length);
        if (firstQuote < 0)
        {
            return null;
        }

        var secondQuote = line.IndexOf('"', firstQuote + 1);
        return secondQuote <= firstQuote + 1 ? null : line[(firstQuote + 1)..secondQuote];
    }

    private static bool TryReadSteamManifest(string manifest, out string name, out string installDirectory, out string applicationId)
    {
        name = string.Empty;
        installDirectory = string.Empty;
        applicationId = Path.GetFileNameWithoutExtension(manifest).Replace("appmanifest_", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (applicationId.Length == 0 || applicationId.Length > 12 || !applicationId.All(char.IsDigit))
        {
            applicationId = string.Empty;
        }
        try
        {
            foreach (var line in File.ReadLines(manifest).Take(120))
            {
                if (VdfValue(line, "name") is { } gameName)
                {
                    name = gameName.Trim();
                }
                else if (VdfValue(line, "installdir") is { } directory)
                {
                    installDirectory = directory.Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return applicationId.Length != 0
            && name.Length is > 0 and <= 120
            && installDirectory.Length is > 0 and <= 120
            && !installDirectory.Contains("..", StringComparison.Ordinal)
            && !installDirectory.Any(character => character is '/' or '\\' || char.IsControl(character));
    }

    private static string? FindBestGameExecutable(string root, string gameName, CancellationToken cancellationToken)
    {
        if (!SafeDirectory(root))
        {
            return null;
        }

        string? best = null;
        var bestScore = long.MinValue;
        var normalizedGame = Normalize(gameName);
        var pending = new Stack<(string Directory, int Depth)>();
        pending.Push((root, 0));
        var scanned = 0;
        while (pending.Count != 0 && scanned < 180)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = pending.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly).Take(80).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                scanned++;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || IsProbablyInstallerOrUninstaller(file))
                {
                    continue;
                }

                var info = new FileInfo(file);
                var executableName = Path.GetFileNameWithoutExtension(file);
                var score = info.Length;
                if (Normalize(executableName) == normalizedGame)
                {
                    score += long.MaxValue / 4;
                }
                else if (normalizedGame.Contains(Normalize(executableName), StringComparison.Ordinal) || Normalize(executableName).Contains(normalizedGame, StringComparison.Ordinal))
                {
                    score += long.MaxValue / 8;
                }

                if (score > bestScore)
                {
                    best = file;
                    bestScore = score;
                }
            }

            if (depth >= 2)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(directory).Take(60).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var childName = Path.GetFileName(child);
                if (!childName.Contains("redist", StringComparison.OrdinalIgnoreCase) && SafeDirectory(child))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }

        return best;
    }

    private static string? ExtractWindowsExecutablePath(string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (value[0] == '"')
        {
            var closing = value.IndexOf('"', 1);
            return closing > 1 ? value[1..closing] : null;
        }

        var exeEnd = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeEnd >= 0 ? value[..(exeEnd + 4)].Trim() : value;
    }

    [SupportedOSPlatform("windows")]
    private static void ScanWindowsStoreApps(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || entries.Count >= MaxEntries)
        {
            return;
        }

        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var powerShell = Path.Combine(systemRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe");
        var explorer = Path.Combine(systemRoot, "explorer.exe");
        if (!File.Exists(powerShell) || !File.Exists(explorer))
        {
            return;
        }

        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = powerShell,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            process.StartInfo.ArgumentList.Add("-NoProfile");
            process.StartInfo.ArgumentList.Add("-NonInteractive");
            process.StartInfo.ArgumentList.Add("-Command");
            process.StartInfo.ArgumentList.Add("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; Get-StartApps | Select-Object -First 300 Name,AppID | ConvertTo-Json -Compress -Depth 2");
            if (!process.Start())
            {
                return;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            process.StandardError.ReadToEndAsync(cancellationToken);
            if (!process.WaitForExit(2500) || process.ExitCode != 0)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                return;
            }

            if (!outputTask.Wait(1000, cancellationToken) || outputTask.Result.Length is 0 or > 512 * 1024)
            {
                return;
            }

            using var document = JsonDocument.Parse(outputTask.Result);
            IEnumerable<JsonElement> applications = document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray().Take(300)
                : document.RootElement.ValueKind == JsonValueKind.Object ? [document.RootElement] : [];
            foreach (var application in applications)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = PropertyString(application, "name")?.Trim();
                var appId = PropertyString(application, "appID") ?? PropertyString(application, "appId");
                if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || string.IsNullOrWhiteSpace(appId) || appId.Length > 180 || appId.Any(char.IsControl) || !appId.All(character => char.IsLetterOrDigit(character) || character is '_' or '.' or '!' or '-'))
                {
                    continue;
                }

                entries.Add(new InstalledApplication(name, appId, "windows-store", "app", ["shell:AppsFolder\\" + appId], explorer));
                if (entries.Count >= MaxEntries)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static int ScanWindowsAppPaths(List<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        var scanned = 0;
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            var registryPaths = hive == Registry.LocalMachine
                ? new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths" }
                : new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths" };
            foreach (var registryPath in registryPaths)
            {
                RegistryKey? root = null;
                try
                {
                    root = hive.OpenSubKey(registryPath, writable: false);
                    if (root is null)
                    {
                        continue;
                    }

                    foreach (var keyName in root.GetSubKeyNames().Take(500))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            using var key = root.OpenSubKey(keyName, writable: false);
                            var value = key?.GetValue(null)?.ToString();
                            scanned++;
                            if (string.IsNullOrWhiteSpace(value))
                            {
                                continue;
                            }

                            var target = ExtractWindowsExecutablePath(Environment.ExpandEnvironmentVariables(value.Trim()));
                            if (target is null || !Path.IsPathFullyQualified(target) || !File.Exists(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            entries.Add(new InstalledApplication(Path.GetFileNameWithoutExtension(target), target, "windows-app-paths", "app"));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
                        {
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
                {
                }
                finally
                {
                    root?.Dispose();
                }
            }
        }

        return scanned;
    }

    private static List<InstalledApplication> Deduplicate(List<InstalledApplication> entries)
    {
        var priority = new Dictionary<string, int>(StringComparer.Ordinal) { ["custom"] = 0, ["steam-library"] = 0, ["epic-library"] = 0, ["gog-library"] = 0, ["riot-library"] = 0, ["windows-app-paths"] = 1, ["windows-start-menu"] = 1, ["user-desktop"] = 1, ["windows-store"] = 2, ["flatpak-user"] = 1, ["flatpak-system"] = 2, ["snap"] = 2, ["system-desktop"] = 3 };
        var best = new Dictionary<string, InstalledApplication>(StringComparer.Ordinal);
        foreach (var entry in entries.Where(entry => entry.Name.Length != 0 && entry.Target.Length != 0).Take(MaxEntries))
        {
            var key = Normalize(entry.Name);
            if (key.Length == 0)
            {
                continue;
            }

            if (!best.TryGetValue(key, out var existing) || priority.GetValueOrDefault(entry.Source, 9) < priority.GetValueOrDefault(existing.Source, 9))
            {
                best[key] = entry;
            }
        }

        return best.Values.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).Take(MaxEntries).ToList();
    }

    private static string? PropertyString(JsonElement item, string name)
    {
        if (item.TryGetProperty(name, out var camel) && camel.ValueKind == JsonValueKind.String)
        {
            return camel.GetString();
        }

        var pascal = char.ToUpperInvariant(name[0]) + name[1..];
        return item.TryGetProperty(pascal, out var legacy) && legacy.ValueKind == JsonValueKind.String ? legacy.GetString() : null;
    }

    private static string[]? ReadTrustedLaunchArguments(JsonElement item)
    {
        var found = item.TryGetProperty("trustedLaunchArguments", out var camel) || item.TryGetProperty("TrustedLaunchArguments", out camel);
        if (!found || camel.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = camel.EnumerateArray().Take(4).Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() : null).ToArray();
        return values.Length is >= 1 and <= 4 && values.All(value => value is { Length: > 0 and <= 220 } && !value.Any(char.IsControl))
            ? values.Cast<string>().ToArray()
            : null;
    }

    private List<InstalledApplication> LoadIndex()
    {
        lock (_sync)
        {
            if (_entries is not null)
            {
                return _entries;
            }

            try
            {
                var json = File.ReadAllText(_indexFilePath);
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return [];
                }

                var entries = new List<InstalledApplication>();
                foreach (var item in document.RootElement.EnumerateArray().Take(MaxEntries))
                {
                    var name = item.GetProperty("name").GetString();
                    var target = item.GetProperty("target").GetString();
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target) || name.Length > 200 || target.Length > 1000)
                    {
                        continue;
                    }

                    var trustedArguments = ReadTrustedLaunchArguments(item);
                    var trustedLauncher = PropertyString(item, "trustedLauncherPath");
                    entries.Add(new InstalledApplication(
                        name,
                        target,
                        PropertyString(item, "source") ?? "unknown",
                        PropertyString(item, "kind") == "game" ? "game" : "app",
                        trustedArguments,
                        trustedLauncher));
                }

                _entries = entries;
                return _entries;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                _entries = [];
                return _entries;
            }
        }
    }

    private async Task<string?> PersistAsync(IReadOnlyList<InstalledApplication> entries, CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(_indexFilePath)!;
            Directory.CreateDirectory(directory);
            var staged = _indexFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = JsonSerializer.Serialize(entries.Select(entry => new { entry.Name, entry.Target, entry.Source, entry.Kind, entry.TrustedLaunchArguments, entry.TrustedLauncherPath }), SerializerOptions);
            await File.WriteAllTextAsync(staged, json, cancellationToken).ConfigureAwait(false);
            File.Move(staged, _indexFilePath, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Application scan completed but the local index could not be persisted: " + ex.Message;
        }
    }

    private static bool SafeDirectory(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string Normalize(string value)
    {
        var chars = value.Trim().ToLowerInvariant().Where(character => char.IsLetterOrDigit(character)).Take(80).ToArray();
        return new string(chars);
    }

    private static double Score(string query, string displayName)
    {
        var candidate = Normalize(displayName);
        if (candidate.Length == 0)
        {
            return 0;
        }

        var best = ScoreKey(query, candidate, exactScore: 100, exactWord: false);
        foreach (var word in displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).Where(word => word.Length > 1).Distinct(StringComparer.Ordinal))
        {
            best = Math.Max(best, ScoreKey(query, word, exactScore: 88, exactWord: true));
        }

        return best;
    }

    private static double ScoreKey(string query, string candidate, double exactScore, bool exactWord)
    {
        if (query == candidate)
        {
            return exactScore;
        }

        if (candidate.StartsWith(query, StringComparison.Ordinal))
        {
            return Math.Max(exactWord ? 74 : 70, (exactWord ? 88 : 94) - (candidate.Length - query.Length));
        }

        if (candidate.Contains(query, StringComparison.Ordinal))
        {
            return 72 * ((double)query.Length / Math.Max(query.Length, candidate.Length)) + 18;
        }

        var distance = Levenshtein(query, candidate);
        return 100.0 * (1.0 - (double)distance / Math.Max(query.Length, candidate.Length));
    }

    private static int Levenshtein(string left, string right)
    {
        if (left.Length > 80 || right.Length > 80)
        {
            return Math.Max(left.Length, right.Length);
        }

        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var i = 1; i <= left.Length; i++)
        {
            var current = new int[right.Length + 1];
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[right.Length];
    }

    private static string FileState(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return $"{path}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path + ":unreadable";
        }
    }
}

public sealed record ApplicationScanResult(bool Success, int Count, int ScannedFiles, string? Error);

public sealed record ApplicationResolution(InstalledApplication? Entry, string? DirectExecutable, IReadOnlyList<string> Candidates)
{
    public static ApplicationResolution Found(InstalledApplication entry) => new(entry, null, []);
    public static ApplicationResolution Direct(string executable) => new(null, executable, []);
    public static ApplicationResolution Missing() => new(null, null, []);
    public static ApplicationResolution Ambiguous(IReadOnlyList<string> candidates) => new(null, null, candidates);
}
