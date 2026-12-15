using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CamraClient;

public sealed class Settings
{
    public string BaseUrl { get; set; } = "https://api.camra.fr/v1";
    public string SiteUrl { get; set; } = "https://camra.fr";
    public string LinkedName { get; set; } = "";
    public string LinkedAvatar { get; set; } = "";
    public string LinkedKeyName { get; set; } = "";
    public string ApiKeyProtected { get; set; } = "";
    public string DefaultModel { get; set; } = "camra-gpt";
    public string DefaultMode { get; set; } = "agent"; // agent | chat
    public string Effort { get; set; } = "default";    // default | low | medium | high
    public string CustomInstructions { get; set; } = "";
    public bool AutoAccept { get; set; } = false;
    public bool SpellCheck { get; set; } = true;
    public bool CollapseLong { get; set; } = true;
    public string Layout { get; set; } = "top";        // top | side
    public string Accent { get; set; } = "#8b5cf6";
    public string Background { get; set; } = "grid";   // grid | particles | none
    public string TimelineWidth { get; set; } = "comfortable";
    public bool AutoCompact { get; set; } = true;
    public int ContextLimit { get; set; } = 200000;
    public int RetainedTokens { get; set; } = 15000;
    public string ContextReserve { get; set; } = "";
    public string SummaryModel { get; set; } = "";     // "" = conversation model
    public bool NotifyOnDone { get; set; } = true;
    public string LastCwd { get; set; } = "";
    public List<string> RecentModels { get; set; } = new();
    public List<string> RecentProjects { get; set; } = new();
    public List<string> OpenTabs { get; set; } = new();
    public string ActiveTab { get; set; } = "";
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    // ---- v0.2 ----
    public string Language { get; set; } = L.SystemDefault();
    public string UiFont { get; set; } = "";
    public string CodeFont { get; set; } = "";
    public double Zoom { get; set; } = 1.0;
    public string ReduceMotion { get; set; } = "system"; // system | on | off
    public bool BgPrepare { get; set; } = true;          // prepare checkpoints in background
    public bool ShowStatusBar { get; set; } = true;
    public bool TerminalOpen { get; set; }
    public List<string> HiddenModels { get; set; } = new();
    public List<Skill> Skills { get; set; } = new();
    public List<McpServerConfig> McpServers { get; set; } = new();
    public string ReaMode { get; set; } = "off";      // off | auto | manual (Rea.cs)
    public List<string> ReaFamilies { get; set; } = new(Rea.DefaultFamilies);
    public Dictionary<string, string> Shortcuts { get; set; } = new();
    public Dictionary<string, bool> Notify { get; set; } = new() { ["agent"] = true, ["permission"] = true, ["error"] = true };
    public Dictionary<string, string> Sounds { get; set; } = new() { ["agent"] = "chime", ["permission"] = "blip", ["error"] = "nope" };
    public bool CloseToTray { get; set; }
    public bool HotkeyEnabled { get; set; } = true;
    public string Hotkey { get; set; } = "Ctrl+Alt+Space";
    public long LowBalanceAlert { get; set; } = 100000;
    public bool AutoUpdate { get; set; } = true;
    public string ProjectsJson { get; set; } = "";       // UI-managed project list (names/order)

    // ---- v0.3 ----
    public List<ScheduledTask> Tasks { get; set; } = new();
    public string DictationEngine { get; set; } = "auto";   // auto (local Whisper, then Windows) | local | api | windows
    public string WhisperModel { get; set; } = "small";     // base | small | turbo (LocalWhisper.Models)
    public string TranscribeModel { get; set; } = "whisper-1";
    public string DictationLang { get; set; } = "";         // "" = interface language
    public bool WebTools { get; set; } = true;
    public string CrashReports { get; set; } = "ask";   // ask | always | never — crash reports to camra.fr (Crash.cs)
    public bool SyncEnabled { get; set; } = true;     // conversation sync with the camra.fr account (needs a key)
    public bool WebApproval { get; set; }
    public bool RemoteEnabled { get; set; }           // "Pilotage depuis camra.fr" (Remote.cs), off by default
    public string RemoteFolder { get; set; } = "";    // the only folder where conversations started from the web may work
    public string RemoteDeviceId { get; set; } = "";  // random id of this PC for camra.fr
    public string RemoteChoice { get; set; } = "";    // "" = never chosen: resellers/admins get remote control on by default; "on" | "off" once chosen
    public bool AutoStart { get; set; }
    public bool InstallDismissed { get; set; }
    public string PreviewUrl { get; set; } = "http://localhost:3000";
    public bool HideTemplates { get; set; }
}

public sealed class ScheduledTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string Model { get; set; } = "";
    public string Mode { get; set; } = "agent";
    public string Kind { get; set; } = "daily";   // daily | weekdays | interval
    public string Time { get; set; } = "08:00";
    public int EveryHours { get; set; } = 4;
    public bool Enabled { get; set; } = true;
    public bool AutoApprove { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long LastRun { get; set; }
    public string LastSession { get; set; } = "";
}

public sealed class Skill
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Content { get; set; } = "";
    public bool Builtin { get; set; }
}

public sealed class McpServerConfig
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public Dictionary<string, string> Env { get; set; } = new();
    public bool Enabled { get; set; } = true;
}

public sealed class Session
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "New conversation";
    public string Model { get; set; } = "";
    public string Mode { get; set; } = "agent";
    public string Effort { get; set; } = "default";
    public string Cwd { get; set; } = "";
    public bool Archived { get; set; }
    public bool Pinned { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string Summary { get; set; } = "";          // compaction checkpoint
    public int SummaryUpTo { get; set; }               // messages before this index are summarized
    public long PromptTokens { get; set; }
    public long CompletionTokens { get; set; }
    public double BalanceUsed { get; set; }            // estimated balance tokens consumed (tokens × model rate)
    public string PrepSummary { get; set; } = "";      // checkpoint prepared in background
    public int PrepUpTo { get; set; }
    public int PrepBase { get; set; } = -1;
    public bool Unread { get; set; }
    public string Worktree { get; set; } = "";         // parallel agents: worktree path
    public string WorktreeBranch { get; set; } = "";
    public string WorktreeRoot { get; set; } = "";     // original repository
    public bool AutoApprove { get; set; }              // scheduled tasks allowed to run tools unattended
    public string TaskId { get; set; } = "";
    public string SyncAccount { get; set; } = "";       // camra account this conversation is synced with ("" = never synced)
    public JsonArray Messages { get; set; } = new();
}

public sealed class Store
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    // must be declared after Json: static initializers run in textual order
    public static readonly Store Instance = new();

    public string DataDir { get; }
    string SessionsDir => Path.Combine(DataDir, "sessions");
    string SettingsPath => Path.Combine(DataDir, "settings.json");
    readonly object _lock = new();
    public Settings Settings { get; set; }

    Store()
    {
        DataDir = Environment.GetEnvironmentVariable("CAMRA_DATA_DIR") is { Length: > 0 } dd ? dd
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CamraClient");
        Directory.CreateDirectory(SessionsDir);
        Settings = Load<Settings>(SettingsPath) ?? new Settings();
        // only Camra's own models are sold since 15/12/2026
        if (!Settings.DefaultModel.StartsWith("camra-", StringComparison.OrdinalIgnoreCase)) Settings.DefaultModel = "camra-gpt";
        if (File.Exists(SettingsPath) && Settings.ApiKeyProtected == "" && File.ReadAllText(SettingsPath).Contains("apiKeyProtected\": \"", StringComparison.Ordinal))
            try { File.Copy(SettingsPath, SettingsPath + ".bak", true); } catch { }
    }

    static T? Load<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default; }
        catch (Exception ex)
        {
            // keep the unreadable file instead of silently overwriting it later
            try { File.Copy(path, path + ".corrupt", true); File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            return default;
        }
    }

    static void AtomicWrite(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public void SaveSettings()
    {
        lock (_lock) AtomicWrite(SettingsPath, JsonSerializer.Serialize(Settings, Json));
    }

    public string ApiKey
    {
        get
        {
            if (Environment.GetEnvironmentVariable("CAMRA_API_KEY") is { Length: > 0 } envKey) return envKey;
            if (string.IsNullOrEmpty(Settings.ApiKeyProtected)) return "";
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Settings.ApiKeyProtected), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch { return ""; }
        }
        set
        {
            Settings.ApiKeyProtected = string.IsNullOrWhiteSpace(value) ? "" :
                Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
            SaveSettings();
        }
    }

    // ---------- sessions ----------
    readonly Dictionary<string, Session> _cache = new();

    string SessionPath(string id) => Path.Combine(SessionsDir, SafeId(id) + ".json");
    static string SafeId(string id) => new(id.Where(char.IsLetterOrDigit).ToArray());

    public Session? GetSession(string id)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(id, out var s)) return s;
            s = Load<Session>(SessionPath(id));
            if (s != null) _cache[id] = s;
            return s;
        }
    }

    public Session CreateSession(string? cwd = null)
    {
        var s = new Session
        {
            Model = Settings.DefaultModel,
            Mode = Settings.DefaultMode,
            Effort = Settings.Effort,
            Cwd = cwd ?? Settings.LastCwd,
        };
        lock (_lock) _cache[s.Id] = s;
        SaveSession(s);
        return s;
    }

    public void SaveSession(Session s)
    {
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string text;
        lock (s) text = JsonSerializer.Serialize(s, Json);
        lock (_lock) AtomicWrite(SessionPath(s.Id), text);
    }

    /// <summary>Writes a session received from another device, keeping its UpdatedAt.</summary>
    public void ImportSession(Session s)
    {
        string text;
        lock (s) text = JsonSerializer.Serialize(s, Json);
        lock (_lock) { _cache[s.Id] = s; AtomicWrite(SessionPath(s.Id), text); }
    }

    public List<string> SessionIds() => Directory.GetFiles(SessionsDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

    public string SyncStatePath => Path.Combine(DataDir, "sync.json");

    public void DeleteSession(string id)
    {
        lock (_lock)
        {
            _cache.Remove(id);
            var p = SessionPath(id);
            if (File.Exists(p)) File.Delete(p);
        }
    }

    public List<JsonObject> ListSessions()
    {
        var list = new List<JsonObject>();
        foreach (var f in Directory.GetFiles(SessionsDir, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(f);
            Session? s;
            lock (_lock) s = _cache.TryGetValue(id, out var c) ? c : null;
            s ??= Load<Session>(f);
            if (s == null) continue;
            list.Add(Summary(s));
        }
        return list.OrderByDescending(o => (long)o["updatedAt"]!).ToList();
    }

    public static JsonObject Summary(Session s) => new()
    {
        ["id"] = s.Id,
        ["title"] = s.Title,
        ["model"] = s.Model,
        ["mode"] = s.Mode,
        ["cwd"] = s.Cwd,
        ["archived"] = s.Archived,
        ["pinned"] = s.Pinned,
        ["updatedAt"] = s.UpdatedAt,
        ["createdAt"] = s.CreatedAt,
        ["messageCount"] = s.Messages.Count,
        ["unread"] = s.Unread,
        ["balanceUsed"] = s.BalanceUsed,
        ["worktree"] = s.Worktree,
        ["worktreeBranch"] = s.WorktreeBranch,
        ["worktreeRoot"] = s.WorktreeRoot,
        ["taskId"] = s.TaskId,
    };
}
