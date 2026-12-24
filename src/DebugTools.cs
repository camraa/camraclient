using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// The agent's side of the crash and driver help: one tool, windows_debug. A dump is read on this PC, then the exact text that would
/// go to the model is shown, every time, whatever "accept automatically" says. Opening a running program is asked first, on its own.
/// </summary>
public static class DebugTools
{
    public const string Tool = "windows_debug";

    public static bool CanUse(Session s, bool remote) => Store.Instance.Settings.DebugTools && s.Mode == "agent" && !s.Work && !s.AutoApprove && !remote && !Spaces.Foreign(s);

    public static void AddTools(JsonArray defs, Session s, bool remote)
    {
        if (!CanUse(s, remote)) return;
        static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
        var win = OperatingSystem.IsWindows();
        defs.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Tool,
                ["description"] = "Read a Windows crash dump on this PC (blue screen or program): probable cause, registers, stack, drivers." + (win
                    ? " Also reads a program stopped in x64dbg or WinDbg (pid), and builds a driver project with short, explained errors. Read-only: put everything you need in one call."
                    : ""),
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = win ? new JsonObject
                    {
                        ["dump"] = P("string", "Path of a .dmp file"),
                        ["pid"] = P("integer", "Program to read; 0 = the one stopped in the debugger"),
                        ["commands"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "WinDbg commands that only read (r, k, u, dq, dt, lm, !analyze -v, !irp…), for a dump or a pid. Default: a summary" },
                        ["build"] = P("string", "Driver project to build (.vcxproj; empty when there is only one)"),
                        ["analysis"] = P("boolean", "With build: also run code analysis"),
                    } : new JsonObject { ["dump"] = P("string", "Path of a .dmp file") },
                    ["required"] = new JsonArray(),
                },
            },
        });
    }

    /// <param name="ask">Shows a request (kind, text) and tells whether the user agreed.</param>
    public static async Task<string> Run(JsonNode args, string cwd, Func<string, string, Task<bool>> ask, CancellationToken ct)
    {
        const string no = "L'utilisateur a refusé. Ne redemande pas la même chose : propose une autre piste.";
        try
        {
            var commands = (args["commands"] as JsonArray)?.Select(c => c?.ToString() ?? "").Where(c => c != "").Take(12).ToList() ?? [];
            foreach (var c in commands) if (Debugger.Refuse(c) is { } why) return $"Refusé, « {c} » : {why}.";
            if (args["build"] is { } b)
            {
                if (!OperatingSystem.IsWindows()) return "Refusé : la compilation d'un driver demande Windows.";
                var project = DriverKit.Pick(cwd, b.ToString());
                if (!await ask("build", project)) return no;
                return (await DriverKit.Build(cwd, project, "Debug", "x64", args["analysis"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true, ct))["text"]!.ToString();
            }
            string text;
            if (args["dump"]?.ToString() is { Length: > 0 } path)
            {
                path = Path.GetFullPath(Path.Combine(cwd == "" ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : cwd, Environment.ExpandEnvironmentVariables(path)));
                if (!File.Exists(path)) return $"Erreur : fichier introuvable : {path}";
                var d = Dump.Open(path); // refuses anything that is not a dump
                if (commands.Count == 0) text = d.Excerpt();
                else
                {
                    if (!await ask("windbg", path + "\n\n" + string.Join("\n", commands))) return no;
                    text = await Debugger.ReadDump(path, commands, ct);
                }
            }
            else if (args["pid"] is { } id && int.TryParse(id.ToString(), out var pid))
            {
                var tid = 0;
                var targets = Debugger.Targets();
                if (pid == 0)
                {
                    if (targets.Count != 1) return targets.Count == 0 ? "Aucun programme n'est ouvert dans un débogueur." : "Plusieurs programmes sont ouverts dans un débogueur : " + string.Join(", ", targets.Select(t => $"{t.Name} ({t.Pid})"));
                    pid = targets[0].Pid;
                }
                if (targets.FirstOrDefault(t => t.Pid == pid) is { } known) tid = known.Tid;
                if (!await ask("process", $"{Debugger.NameOf(pid)} (PID {pid})\n\n" + string.Join("\n", commands.Count > 0 ? commands : Debugger.Snapshot))) return no;
                text = await Debugger.ReadProcess(pid, tid, commands.Count > 0 ? commands : null, ct);
            }
            else return "Erreur : donne « dump », « pid » ou « build ».";
            return await ask("send", text) ? text : no;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "Erreur : " + ex.Message; }
    }
}
