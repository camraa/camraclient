using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>One-click setup of other AI tools (Claude Code, Codex, OpenAI-compatible env vars) with the CAMRA key.</summary>
public static class Integrations
{
    static string Home => Environment.GetEnvironmentVariable("CAMRA_HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static bool DryEnv => Environment.GetEnvironmentVariable("CAMRA_DRYRUN_ENV") == "1";
    static string ApiV1 => (Environment.GetEnvironmentVariable("CAMRA_BASE_URL") is { Length: > 0 } b ? b : Store.Instance.Settings.BaseUrl).TrimEnd('/');
    static string ApiRoot => Regex.Replace(ApiV1, "/v1$", "");

    static string ClaudeSettings => Path.Combine(Home, ".claude", "settings.json");
    static string CodexConfig => Path.Combine(Home, ".codex", "config.toml");
    const string Begin = "# >>> CAMRA (géré par CAMRA Client)";
    const string End = "# <<< CAMRA";
    const string Disabled = "# camra-disabled: ";

    static string? Which(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".ps1", "" })
            {
                try { var p = Path.Combine(dir.Trim(), exe + ext); if (File.Exists(p)) return p; } catch { }
            }
        return null;
    }

    static string UserEnv(string name) => OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? "" : ShellEnv.Get(Home, name);

    static void SetUserEnv(string name, string? value)
    {
        if (DryEnv) return;
        if (!OperatingSystem.IsWindows()) { ShellEnv.Set(Home, name, value); return; }
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
    }

    static string Mask(string k) => k.Length > 10 ? k[..6] + "…" + k[^4..] : "••••";

    public static JsonArray Status()
    {
        var arr = new JsonArray();
        // Claude Code
        bool claudeOn = false;
        try
        {
            if (File.Exists(ClaudeSettings))
            {
                var j = JsonNode.Parse(File.ReadAllText(ClaudeSettings));
                // set up before v0.11 (no ANTHROPIC_MODEL): Claude Code would still ask for models Camra no longer sells
                claudeOn = j?["env"]?["ANTHROPIC_BASE_URL"]?.ToString()?.TrimEnd('/') == ApiRoot
                    && (j?["env"]?["ANTHROPIC_MODEL"]?.ToString() ?? "").StartsWith("camra-", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }
        arr.Add(new JsonObject
        {
            ["id"] = "claude", ["name"] = "Claude Code", ["installed"] = Which("claude") != null, ["configured"] = claudeOn,
            ["detail"] = "Écrit ANTHROPIC_BASE_URL et ANTHROPIC_AUTH_TOKEN dans ~/.claude/settings.json (format /v1/messages).",
            ["file"] = ClaudeSettings,
        });
        // Codex
        bool codexOn = false;
        try { codexOn = File.Exists(CodexConfig) && File.ReadAllText(CodexConfig) is var ct && ct.Contains(Begin) && ct.Contains($"model = \"{Model}\""); } catch { }
        arr.Add(new JsonObject
        {
            ["id"] = "codex", ["name"] = "Codex CLI", ["installed"] = Which("codex") != null, ["configured"] = codexOn,
            ["detail"] = "Ajoute le fournisseur « camra » dans ~/.codex/config.toml et la variable CAMRA_API_KEY.",
            ["file"] = CodexConfig,
        });
        // Env vars
        arr.Add(new JsonObject
        {
            ["id"] = "env", ["name"] = "Variables OpenAI (Cursor, scripts, SDK…)", ["installed"] = true,
            ["configured"] = UserEnv("OPENAI_BASE_URL").TrimEnd('/') == ApiV1,
            ["detail"] = "Définit OPENAI_BASE_URL et OPENAI_API_KEY pour ton compte Windows. Remplace une éventuelle clé OpenAI existante.",
            ["file"] = OperatingSystem.IsWindows() ? "Variables d'environnement utilisateur" : ShellEnv.FilePath(Home),
        });
        return arr;
    }

    // Camra only sells its own models (15/12/2026): the tools are pointed at them
    const string Model = "camra-gpt", FastModel = "camra-arion";

    public static string Preview(string id)
    {
        var key = Mask(Store.Instance.ApiKey);
        return id switch
        {
            "claude" => $"{ClaudeSettings}\n\n\"env\": {{\n  \"ANTHROPIC_BASE_URL\": \"{ApiRoot}\",\n  \"ANTHROPIC_AUTH_TOKEN\": \"{key}\",\n  \"ANTHROPIC_MODEL\": \"{Model}\",\n  \"ANTHROPIC_DEFAULT_HAIKU_MODEL\": \"{FastModel}\",\n  \"ANTHROPIC_DEFAULT_SONNET_MODEL\": \"{Model}\",\n  \"ANTHROPIC_DEFAULT_OPUS_MODEL\": \"{Model}\"\n}}",
            "codex" => $"{CodexConfig}\n\nmodel = \"{Model}\"\nmodel_provider = \"camra\"\n\n[model_providers.camra]\nname = \"CAMRA\"\nbase_url = \"{ApiV1}\"\nenv_key = \"CAMRA_API_KEY\"\nwire_api = \"responses\"\n\n+ variable utilisateur CAMRA_API_KEY = {key}",
            "env" => $"OPENAI_BASE_URL = {ApiV1}\nOPENAI_API_KEY = {key}",
            _ => ""
        };
    }

    public static void Apply(string id)
    {
        var key = Store.Instance.ApiKey;
        if (key == "") throw new Exception("Connecte d'abord ton compte ou ajoute une clé API.");
        switch (id)
        {
            case "claude":
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ClaudeSettings)!);
                JsonObject j = new();
                if (File.Exists(ClaudeSettings))
                {
                    var text = File.ReadAllText(ClaudeSettings);
                    if (!File.Exists(ClaudeSettings + ".camra-backup")) File.WriteAllText(ClaudeSettings + ".camra-backup", text);
                    j = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new();
                }
                var env = j["env"] as JsonObject ?? new JsonObject();
                env["ANTHROPIC_BASE_URL"] = ApiRoot;
                env["ANTHROPIC_AUTH_TOKEN"] = key;
                // only Camra's own models are sold since 15/12/2026: Claude Code's default models would be refused
                env["ANTHROPIC_MODEL"] = Model;
                env["ANTHROPIC_DEFAULT_HAIKU_MODEL"] = FastModel;
                env["ANTHROPIC_DEFAULT_SONNET_MODEL"] = Model; // "/model sonnet" or "opus" in Claude Code
                env["ANTHROPIC_DEFAULT_OPUS_MODEL"] = Model;
                j["env"] = env;
                File.WriteAllText(ClaudeSettings, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                break;
            }
            case "codex":
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CodexConfig)!);
                var text = File.Exists(CodexConfig) ? File.ReadAllText(CodexConfig) : "";
                if (text != "" && !File.Exists(CodexConfig + ".camra-backup")) File.WriteAllText(CodexConfig + ".camra-backup", text);
                text = StripCodex(text);
                // top-level keys must precede the first [table]: disable an existing model_provider there
                var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].TrimStart().StartsWith("[")) break;
                    if (Regex.IsMatch(lines[i], @"^\s*(model_provider|model)\s*=")) lines[i] = Disabled + lines[i];
                }
                var head = $"{Begin}\nmodel = \"{Model}\"\nmodel_provider = \"camra\"\n{End}\n";
                var tail = $"\n{Begin}\n[model_providers.camra]\nname = \"CAMRA\"\nbase_url = \"{ApiV1}\"\nenv_key = \"CAMRA_API_KEY\"\nwire_api = \"responses\"\n{End}\n";
                File.WriteAllText(CodexConfig, head + string.Join("\n", lines).TrimEnd() + "\n" + tail, new UTF8Encoding(false));
                SetUserEnv("CAMRA_API_KEY", key);
                break;
            }
            case "env":
                SetUserEnv("OPENAI_BASE_URL", ApiV1);
                SetUserEnv("OPENAI_API_KEY", key);
                break;
            default: throw new Exception("Intégration inconnue.");
        }
    }

    static string StripCodex(string text)
    {
        text = Regex.Replace(text, Regex.Escape(Begin) + @"[\s\S]*?" + Regex.Escape(End) + @"\r?\n?", "");
        text = text.Replace(Disabled, "");
        return text;
    }

    public static void Remove(string id)
    {
        switch (id)
        {
            case "claude":
                if (!File.Exists(ClaudeSettings)) return;
                var j = JsonNode.Parse(File.ReadAllText(ClaudeSettings)) as JsonObject;
                if (j?["env"] is JsonObject env)
                {
                    if (env["ANTHROPIC_BASE_URL"]?.ToString()?.TrimEnd('/') == ApiRoot) {
                        env.Remove("ANTHROPIC_BASE_URL"); env.Remove("ANTHROPIC_AUTH_TOKEN");
                        if (env["ANTHROPIC_MODEL"]?.ToString() == Model) env.Remove("ANTHROPIC_MODEL");
                        if (env["ANTHROPIC_DEFAULT_HAIKU_MODEL"]?.ToString() == FastModel) env.Remove("ANTHROPIC_DEFAULT_HAIKU_MODEL");
                        if (env["ANTHROPIC_DEFAULT_SONNET_MODEL"]?.ToString() == Model) env.Remove("ANTHROPIC_DEFAULT_SONNET_MODEL");
                        if (env["ANTHROPIC_DEFAULT_OPUS_MODEL"]?.ToString() == Model) env.Remove("ANTHROPIC_DEFAULT_OPUS_MODEL");
                    }
                    if (env.Count == 0) j.Remove("env");
                    File.WriteAllText(ClaudeSettings, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                }
                break;
            case "codex":
                if (File.Exists(CodexConfig)) File.WriteAllText(CodexConfig, StripCodex(File.ReadAllText(CodexConfig)).TrimStart('\n'), new UTF8Encoding(false));
                SetUserEnv("CAMRA_API_KEY", null);
                break;
            case "env":
                if (UserEnv("OPENAI_BASE_URL").TrimEnd('/') == ApiV1) { SetUserEnv("OPENAI_BASE_URL", null); SetUserEnv("OPENAI_API_KEY", null); }
                break;
        }
    }
}
