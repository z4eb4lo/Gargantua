using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar;

/// Leave: не трогать. Confine: прижать к одному ядру. Freeze: остановить до конца игры или до Alt+Tab.
public enum Fate { Leave, Confine, Freeze }

public readonly record struct Sentence(Fate Fate, string Reason);

/// Sounding: процессы со звуком прямо сейчас. Busy: активно качают или пишут на диск.
public sealed record Surroundings(int GamePid, int OwnPid, int FrontPid, IReadOnlySet<int> Sounding, IReadOnlySet<int> Busy, IReadOnlyDictionary<string, Fate> Fates)
{
    static readonly HashSet<int> Nobody = [];

    /// Процессы известных игр, даже если игра ещё не распознана как запущенная.
    public IReadOnlySet<int> Games { get; init; } = Nobody;

    /// Нагружают видеокарту прямо сейчас: при ручном розжиге это, скорее всего, и есть игра.
    public IReadOnlySet<int> Drawing { get; init; } = Nobody;
}

/// Решает судьбу фоновых программ. Чистая логика: ничего не открывает и не меняет.
public static class BackgroundPolicy
{
    const long WorthFreezing = 150L << 20;

    static HashSet<string> Names(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    /// Сеть этой машины: VPN, прокси, обход блокировок. Не трогаем ни при каких условиях.
    static readonly HashSet<string> Network = Names(
        "quattro_vpn", "quattro-tunnel", "ClaudeQuattro", "Happ", "happd", "HappProxyBackground", "HappRoute", "HappService", "xray", "sing-box", "v2ray", "clash", "mihomo", "hysteria",
        "tailscaled", "tailscale-ipn", "tailscale", "AmneziaVPN", "AmneziaVPN-service", "amneziawg", "wireguard", "openvpn", "ag_dnsx", "tg-ws-proxy", "TgWsProxy_windows", "zapret", "winws", "winws2",
        "goodbyedpi", "tor", "wlanext", "WUDFHost", "dnscrypt-proxy", "nekoray", "nekobox", "hiddify", "warp-svc", "Cloudflare WARP");

    /// Система, звук, ввод, видеодрайвер, античиты: от них зависит сама игра.
    static readonly HashSet<string> Vital = Names(
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso", "svchost", "dwm", "fontdrvhost", "audiodg", "sihost", "ctfmon", "conhost", "explorer", "dllhost", "taskhostw", "RuntimeBroker",
        "ShellHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost", "ApplicationFrameHost", "CrossDeviceResume", "SystemSettings", "LogonUI", "WmiPrvSE", "spoolsv", "Taskmgr",
        "Registry", "Memory Compression", "Secure System", "vmmem", "vmmemCmZygote", "vmmemWSL", "vmcompute", "vmwp", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "nvcontainer", "NVDisplay.Container", "NVIDIA Overlay", "NVIDIA App", "nvsphelper64", "RtkAudUService64", "RtkUWP", "RTSS", "RTSSHooksLoader64", "MSIAfterburner",
        "PowerToys", "PowerToys.FancyZones", "PowerToys.KeyboardManagerEngine", "PowerToys.MouseWithoutBorders", "PowerToys.QuickAccess", "PowerToys.AlwaysOnTop", "Microsoft.CmdPal.UI", "PowerToys.PowerLauncher",
        "lghub", "lghub_agent", "Razer Synapse Service", "iCUE", "SteelSeriesGG", "AutoHotkey64", "AutoHotkey32", "x360ce", "DS4Windows",
        "vgc", "vgtray", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "HoYoKProtect", "FACEITService");

    /// То, через что запускают игры, и помощники самих игр.
    static readonly HashSet<string> Launchers = Names("HYP", "HoYoPlay", "unlockfps_nc", "unlockfps", "steam", "steamwebhelper", "GameOverlayUI", "RiotClientServices", "EpicGamesLauncher", "sklauncher", "javaw");

    /// Службы и фоновые едоки, которым одного ядра хватит за глаза.
    static readonly HashSet<string> Hogs = Names(
        "SearchIndexer", "SearchProtocolHost", "SearchFilterHost", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "UsoClient", "CompatTelRunner", "DismHost", "OfficeClickToRun", "OneDrive.Sync.Service",
        "postgres", "mysqld", "sqlservr", "mongod", "hydra_service", "PolynomAppServer", "MathWorksServiceHost", "Everything", "GoogleUpdater", "updater", "MicrosoftEdgeUpdate", "defrag", "Discord");

    /// Молчаливые тяжеловесы: их остановку во время игры никто не заметит.
    static readonly HashSet<string> Sleepers = Names(
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "browser", "arc", "Code", "Cursor", "devenv", "rider64", "pycharm64", "idea64", "webstorm64", "clion64", "studio64",
        "CurseForge", "EpicWebHelper", "RiotClientUx", "RiotClientUxRender", "GitHubDesktop", "Notion", "Obsidian", "Figma", "Postman", "Teams", "ms-teams", "Slack", "Spotify", "Zoom",
        "WINWORD", "EXCEL", "POWERPNT", "ONENOTE", "OUTLOOK", "olk", "Acrobat", "AcroCEF", "Photoshop", "Illustrator", "KOMPAS", "sldworks", "LM Studio", "PhoneExperienceHost", "Widgets", "WidgetService");

    /// Работает само, пока человек играет: агенты, обучение, рендер, сборки. Остановка испортит результат.
    static readonly HashSet<string> Workers = Names(
        "opencode", "claude", "codex", "ChatGPT", "node", "python", "pythonw", "uv", "cargo", "rustc", "dotnet", "msbuild", "cl", "ninja", "cmake", "java", "blender", "ffmpeg", "HandBrakeCLI", "obs64",
        "llama-server", "ollama", "ollama_llama_server", "MATLAB", "MATLABWindow", "WindowsTerminal", "pwsh", "powershell", "cmd", "qbittorrent", "Telegram", "Albina", "7zG", "7z", "WinRAR", "robocopy");

    public static IReadOnlyDictionary<int, Sentence> Judge(IReadOnlyList<ProcessInfo> processes, Surroundings x)
    {
        var byId = processes.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());

        ProcessInfo? ParentOf(ProcessInfo p) =>
            byId.TryGetValue(p.ParentId, out var parent) && parent.Id != p.Id && parent.StartTicks <= p.StartTicks ? parent : null; // номер мог достаться другому

        // Семья: верхний предок, запущенный оболочкой или системой, со всеми потомками.
        var family = new Dictionary<int, int>();
        int RootOf(ProcessInfo p)
        {
            var path = new List<int>();
            var at = p;
            for (var depth = 0; depth < 32; depth++)
            {
                if (family.TryGetValue(at.Id, out var known)) { foreach (var i in path) family[i] = known; return known; }
                path.Add(at.Id);
                if (ParentOf(at) is not { } parent || Vital.Contains(parent.ShortName)) break;
                at = parent;
            }
            foreach (var i in path) family[i] = at.Id;
            return at.Id;
        }
        var families = processes.GroupBy(RootOf).ToDictionary(g => g.Key, g => g.ToArray());

        var gameFamily = byId.TryGetValue(x.GamePid, out var game) ? RootOf(game) : -1;
        var verdicts = new Dictionary<int, Sentence>(processes.Count);
        foreach (var (root, members) in families)
        {
            var common = Together(byId[root], members, root == gameFamily, x);
            foreach (var p in members) verdicts[p.Id] = common ?? Alone(p);
        }
        return verdicts;
    }

    /// Решение на всю семью: останавливать половину браузера нельзя.
    static Sentence? Together(ProcessInfo root, ProcessInfo[] members, bool isGame, Surroundings x)
    {
        bool Any(HashSet<string> names) => members.Any(m => names.Contains(m.ShortName));

        if (isGame || members.Any(m => x.Games.Contains(m.Id))) return new(Fate.Leave, "сама игра");
        if (members.Any(m => m.Id == x.OwnPid)) return new(Fate.Leave, "это я");
        if (Any(Network)) return new(Fate.Leave, "сеть не трогаю");
        if (Any(Launchers)) return new(Fate.Leave, "запускает игры");
        if (Vital.Contains(root.ShortName)) return null;
        if (members.FirstOrDefault(m => x.Fates.ContainsKey(m.ShortName)) is { } ruled) return new(x.Fates[ruled.ShortName], "вы так решили");
        if (members.Any(m => x.Sounding.Contains(m.Id))) return new(Fate.Leave, "звучит прямо сейчас");
        if (members.Any(m => m.Id == x.FrontPid)) return new(Fate.Leave, "открыто перед вами");
        if (members.Any(m => x.Drawing.Contains(m.Id))) return new(Fate.Leave, "рисует на видеокарте");
        if (root.Session == 0) return null;
        if (!Sleepers.Contains(root.ShortName)) return null;
        if (Any(Workers)) return new(Fate.Confine, "внутри идёт работа");
        if (members.Any(m => x.Busy.Contains(m.Id))) return new(Fate.Confine, "качает или пишет на диск");
        if (members.Sum(m => m.PrivateBytes) < WorthFreezing) return new(Fate.Confine, "слишком лёгкое, чтобы замораживать");
        return new(Fate.Freeze, "молчит и занимает память");
    }

    static Sentence Alone(ProcessInfo p) =>
        Vital.Contains(p.ShortName) ? new(Fate.Leave, "нужно системе")
        : Hogs.Contains(p.ShortName) ? new(Fate.Confine, "фоновый едок")
        : p.Session == 0 ? new(Fate.Leave, "служба")
        : new(Fate.Confine, "фон");
}
