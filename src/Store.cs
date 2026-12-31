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
    public string Style { get; set; } = "";            // last writing style chosen, for a new conversation (Styles.cs)
    public string CustomInstructions { get; set; } = "";
    public bool AutoAccept { get; set; } = false;
    public bool SpellCheck { get; set; } = true;
    public bool CollapseLong { get; set; } = true;
    public string Layout { get; set; } = "top";        // top | side
    public string Accent { get; set; } = "#8b5cf6";
    public string Theme { get; set; } = "camra";       // wwwroot/themes.js; "system" follows Windows
    public string WindowColor { get; set; } = Welcome.DefaultColor; // background of that theme: the window has it before the page is there
    public string FirstRun { get; set; } = "";         // guide of the first launch (first-run.js): "" = not started, "folder" | "try" = where it stopped, "done"
    public string Background { get; set; } = "grid";   // grid | particles | none
    public string TimelineWidth { get; set; } = "comfortable";
    public bool AutoCompact { get; set; } = true;
    public int ContextLimit { get; set; } = 200000;
    public int SummaryAt { get; set; } = 60000;        // tokens from which a conversation is summarized, to pay less at each message; 0 = only near ContextLimit
    public long MessageCap { get; set; }               // most tokens of the balance for one message (Budget.cs); 0 = no limit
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
    public string HotkeyAction { get; set; } = "quick";  // quick (small window over the other apps) | window
    public bool Bubble { get; set; }                     // floating button over the other apps (Bubble.cs), off by default
    public int? BubbleX { get; set; }                    // where the user left it, in pixels of the desktop
    public int? BubbleY { get; set; }
    public long LowBalanceAlert { get; set; } = 100000;
    public bool AutoUpdate { get; set; } = true;
    public string ProjectsJson { get; set; } = "";       // UI-managed project list (names/order)

    // ---- v0.3 ----
    public List<ScheduledTask> Tasks { get; set; } = new();
    public string DictationEngine { get; set; } = "auto";   // auto (local Whisper, then Windows) | local | windows
    public string WhisperModel { get; set; } = "small";     // base | small | turbo (LocalWhisper.Models)
    public string DictationLang { get; set; } = "";         // "" = interface language
    public bool DictateAnywhere { get; set; } = true;       // shortcut that dictates into any application (DictateWindow.cs)
    public string DictateHotkey { get; set; } = "Ctrl+Alt+D";
    public bool WebTools { get; set; } = true;
    public bool ProjectMap { get; set; } = true;
    public string CrashReports { get; set; } = "ask";   // ask | always | never — crash reports to camra.fr (Crash.cs)
    public bool SyncEnabled { get; set; } = true;     // conversation sync with the camra.fr account (needs a key)
    public bool WebApproval { get; set; }
    public bool BrowserControl { get; set; }          // the agent may drive its own browser window (Browser.cs), off by default
    public bool PcControl { get; set; }               // the agent may use the programs of this PC (Pc.cs), off by default
    public bool RemoteEnabled { get; set; }           // "Pilotage depuis camra.fr" (Remote.cs), off by default
    public string RemoteFolder { get; set; } = "";    // the only folder where conversations started from the web may work
    public bool RemoteTerminal { get; set; }          // commands typed on camra.fr/app/ may run in that folder: only switched on this PC
    public string RemoteDeviceId { get; set; } = "";  // random id of this PC for camra.fr
    public string RemoteChoice { get; set; } = "";    // "" = never chosen; "on" | "off" once chosen ("default" = turned on by v0.8-0.11 without asking)
    public bool AutoStart { get; set; }
    public bool InstallDismissed { get; set; }
    public string PreviewUrl { get; set; } = "http://localhost:3000";
    public bool HideTemplates { get; set; }

    // ---- v0.15 ----
    public List<CommandRule> CommandRules { get; set; } = new();
    public bool DebugTools { get; set; } = true;         // the agent may read crash dumps and stopped programs, asked each time (DebugTools.cs)
    public bool AutoTest { get; set; } = true;           // run the project's tests after the agent changed code (AutoTest.cs)
    public List<ProjectTests> ProjectTests { get; set; } = new();

    // ---- v0.19 ----
    public List<Hook> Hooks { get; set; } = new();       // written by the user (Hooks.cs)
    public List<Plugin> Plugins { get; set; } = new();   // only changed by Plugins.cs
    public List<McpRule> McpRules { get; set; } = new(); // MCP tools that do not ask any more in a project, only changed by McpRules.cs
    public List<string> ReverseOff { get; set; } = new() { "frida" }; // programs of ReverseTools.cs the agent may not use; Frida acts on running programs: off until chosen

    // ---- v0.22 ----
    public bool EarlyUpdates { get; set; }               // new versions as soon as the first customers get them (Updater.Offer)
    public string UpdateGroupId { get; set; } = "";      // random, never sent: which part of the customers this computer is in
}

public sealed class ScheduledTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string Model { get; set; } = "";
    public string Mode { get; set; } = "agent";
    public string Kind { get; set; } = "daily";   // daily | weekdays | weekly (Days) | once (Date) | interval
    public string Time { get; set; } = "08:00";
    public List<int> Days { get; set; } = new();   // 0 = Sunday … 6 = Saturday
    public string Date { get; set; } = "";         // yyyy-MM-dd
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

/// <summary>"Toujours autoriser" for a command, in one project folder (Permissions.cs).</summary>
public sealed class CommandRule
{
    public string Cwd { get; set; } = "";
    public string Rule { get; set; } = "";      // exact command, or "npm run *"
}

/// <summary>The user's choice for the tests of one project folder (AutoTest.cs).</summary>
public sealed class ProjectTests
{
    public string Cwd { get; set; } = "";
    public string Command { get; set; } = "";   // "" = detected
    public bool Off { get; set; }
}

public sealed class McpServerConfig
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public Dictionary<string, string> Env { get; set; } = new();
    public string Url { get; set; } = "";                             // remote server (McpHttp.cs): then Command is empty
    public Dictionary<string, string> Headers { get; set; } = new();  // sent to the remote server, e.g. an API key
    public string Scope { get; set; } = "";                           // permissions asked at sign-in when the server names none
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
    public string WorktreeBase { get; set; } = "";     // commit it started from
    public string ParallelId { get; set; } = "";       // agents started together (ParallelAgents.cs)
    public bool ParallelSplit { get; set; }            // each has its own task: keeping one never removes the others
    public bool AutoApprove { get; set; }              // scheduled tasks allowed to run tools unattended
    public string TaskId { get; set; } = "";
    public bool Work { get; set; }                     // Work mode (Work.cs): for people who do not write code
    public string BranchOf { get; set; } = "";          // conversation this one was branched from (Rewind.Branch, CAMRA Web)
    public string Style { get; set; } = "";             // writing style (Styles.cs), "" = normal
    public bool Private { get; set; }                   // only in memory: never written, synced or shown on the web, and always in Chat mode
    public string SyncAccount { get; set; } = "";       // camra account this conversation is synced with ("" = never synced)
    public GuidedJob? Guided { get; set; }              // bug to reproduce or code to translate (Guided.cs)
    public GoalJob? Goal { get; set; }                  // goal to reach without stopping (Goal.cs)
    public SwarmJob? Swarm { get; set; }                // coordinator or agent of a team (Swarm.cs)
    /// <summary>The user's project folder, also when the agent works in a copy of it.</summary>
    [JsonIgnore] public string Project => Swarm?.Origin is { Length: > 0 } o ? o : WorktreeRoot != "" ? WorktreeRoot : Cwd;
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
        Settings.DefaultModel = Sold(Settings.DefaultModel);
        if (Settings.SummaryModel != "") Settings.SummaryModel = Sold(Settings.SummaryModel);
        foreach (var t in Settings.Tasks) if (t.Model != "") t.Model = Sold(t.Model);
        if (Settings.DictationEngine is not ("auto" or "local" or "windows")) Settings.DictationEngine = "auto"; // "api" removed in v0.11.1
        // remote control is only on when the user switched it on (older versions turned it on for resellers/admins)
        if (Settings.RemoteChoice == "default") { Settings.RemoteEnabled = false; Settings.RemoteChoice = ""; }
        if (File.Exists(SettingsPath) && Settings.ApiKeyProtected == "" && File.ReadAllText(SettingsPath).Contains("apiKeyProtected\": \"", StringComparison.Ordinal))
            try { File.Copy(SettingsPath, SettingsPath + ".bak", true); } catch { }
    }

    /// <summary>Camra only sells its own models since 15/12/2026: any other id (old conversation, task, web command) becomes camra-gpt.</summary>
    public static string Sold(string? model) =>
        model is { Length: > 0 } m && m.StartsWith("camra-", StringComparison.OrdinalIgnoreCase) ? m : "camra-gpt";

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
        UpdateGuard.Retry(() => // an antivirus or a backup may hold the file for a moment
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        });
    }

    public void SaveSettings()
    {
        lock (_lock) AtomicWrite(SettingsPath, JsonSerializer.Serialize(Settings, Json));
    }

    /// <summary>Changes the settings and writes them. The lists of the settings are only changed here: a save on another thread reads them.</summary>
    public void ChangeSettings(Action<Settings> change)
    {
        lock (_lock) { change(Settings); SaveSettings(); }
    }

    static readonly Dictionary<string, System.Reflection.PropertyInfo> SettingsByName =
        typeof(Settings).GetProperties().Where(p => p.CanWrite).ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));

    /// <summary>What a page saves: only the settings it names change. Never the whole object: two saves at the same moment would undo each other.</summary>
    public void ChangeSettings(JsonObject changes)
    {
        var named = changes.Where(kv => kv.Key is not ("apiKeyProtected" or "plugins" or "mcpRules") && SettingsByName.ContainsKey(kv.Key)).ToList();
        var given = new JsonObject(named.Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone()))).Deserialize<Settings>(Json)!;
        Hooks.Clean(given.Hooks);
        ChangeSettings(st => { foreach (var (name, _) in named) { var p = SettingsByName[name]; p.SetValue(st, p.GetValue(given)); } });
    }

    public JsonObject SettingsNode()
    {
        lock (_lock) return JsonSerializer.SerializeToNode(Settings, Json)!.AsObject();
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
    readonly HashSet<string> _deleted = new(); // an answer that was being written must not bring its deleted conversation back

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

    /// <param name="secret">Private conversation: it stays in memory and disappears with the application.</param>
    public Session CreateSession(string? cwd = null, bool secret = false)
    {
        var s = new Session
        {
            Model = Settings.DefaultModel,
            Mode = Settings.DefaultMode,
            Effort = Settings.Effort,
            Cwd = cwd ?? Settings.LastCwd,
        };
        if (secret) (s.Private, s.Mode, s.Cwd, s.Title) = (true, "chat", "", L.T("Conversation privée"));
        lock (_lock) _cache[s.Id] = s;
        SaveSession(s);
        return s;
    }

    /// <param name="touch">false: something of this PC only (read / unread, prepared summary). The conversation keeps its date and is not sent again.</param>
    public void SaveSession(Session s, bool touch = true)
    {
        if (touch) s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (s.Private) return;
        string text;
        lock (s) text = JsonSerializer.Serialize(s, Json);
        try { lock (_lock) if (!_deleted.Contains(s.Id)) AtomicWrite(SessionPath(s.Id), text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new IOException(L.T("La conversation n'a pas pu être enregistrée sur ce PC : {0}", ex.Message), ex); }
    }

    /// <summary>Writes a session received from another device, keeping its UpdatedAt.</summary>
    /// <param name="keepInCache">false (sync): only replace the in-memory copy when the conversation is already loaded, so
    /// the whole history does not stay in memory.</param>
    public void ImportSession(Session s, bool keepInCache = true)
    {
        s.Private = false; // what comes from a file or from the account is not private
        s.Guided = null;   // its commands are for the PC where it was started
        s.Goal = null;
        s.Swarm = null;
        string text;
        lock (s) text = JsonSerializer.Serialize(s, Json);
        lock (_lock)
        {
            _deleted.Remove(s.Id);
            if (keepInCache || _cache.ContainsKey(s.Id)) _cache[s.Id] = s;
            AtomicWrite(SessionPath(s.Id), text);
        }
    }

    /// <summary>The loaded conversation, or a fresh read of its file that is not kept in memory (sync, background work).</summary>
    public Session? Peek(string id)
    {
        lock (_lock) if (_cache.TryGetValue(id, out var s)) return s;
        return Load<Session>(SessionPath(id));
    }

    /// <summary>Last write time of the conversation file (ticks, 0 if missing): lets the sync skip files that did not change.</summary>
    public long Stamp(string id)
    {
        try { var p = SessionPath(id); return File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : 0; } catch { return 0; }
    }

    /// <summary>Ties a conversation to a camra account without losing a change made meanwhile to its loaded copy.</summary>
    public void SetSyncAccount(Session loaded, string account)
    {
        lock (_lock)
        {
            if (_deleted.Contains(loaded.Id)) return;
            var s = _cache.TryGetValue(loaded.Id, out var c) ? c : loaded;
            s.SyncAccount = account;
            string text;
            lock (s) text = JsonSerializer.Serialize(s, Json);
            AtomicWrite(SessionPath(s.Id), text);
        }
    }

    public List<string> SessionIds() => Directory.GetFiles(SessionsDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

    public string SyncStatePath => Path.Combine(DataDir, "sync.json");

    public void DeleteSession(string id)
    {
        lock (_lock)
        {
            _deleted.Add(id);
            _cache.Remove(id);
            var p = SessionPath(id);
            if (File.Exists(p)) File.Delete(p);
        }
        Changes.Forget(id);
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
        ["parallelId"] = s.ParallelId,
        ["parallelSplit"] = s.ParallelSplit,
        ["taskId"] = s.TaskId,
        ["private"] = s.Private,
        ["guided"] = Guided.Shown(s),
        ["goal"] = Goals.Shown(s),
        ["swarm"] = Swarm.Shown(s),
        ["style"] = s.Style,
        ["work"] = s.Work,
    };
}
