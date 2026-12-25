using System.Globalization;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// schedule_task: "chaque matin à 8 h, résume mes mails de build" said in a conversation becomes a scheduled task.
/// Always confirmed on a card, whatever the other permissions, and the task never gets the right to act without asking:
/// only the user gives it, in Settings.
/// </summary>
public static class Schedule
{
    public const string Tool = "schedule_task";
    const int MaxTasks = 50;
    static readonly string[] DayNames = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    /// <summary>Not from camra.fr, and not from a task that runs on its own: it could multiply itself.</summary>
    public static bool Can(Session s, bool remote) => s.Mode == "agent" && !remote && !s.AutoApprove && s.TaskId == "";

    static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };

    public static void AddTools(JsonArray defs, Session s, bool remote)
    {
        if (!Can(s, remote)) return;
        defs.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Tool,
                ["description"] = "Create a scheduled task: the prompt is sent to a new agent at the chosen times, in this project folder. Only when the user asks for something recurring or for later. The user confirms it.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["name"] = P("string", "A few words"),
                        ["prompt"] = P("string", "Self-contained instructions: that agent does not see this conversation"),
                        ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("daily", "weekdays", "weekly", "once", "interval"), ["description"] = "weekdays = Monday to Friday, weekly = the chosen days" },
                        ["time"] = P("string", "HH:MM, 24-hour local time (all kinds but interval)"),
                        ["days"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(DayNames.Select(d => (JsonNode)d).ToArray()) }, ["description"] = "For weekly" },
                        ["date"] = P("string", "YYYY-MM-DD, for once"),
                        ["every_hours"] = P("integer", "1 to 168, for interval"),
                    },
                    ["required"] = new JsonArray("name", "prompt", "kind"),
                },
            },
        });
    }

    static string Str(JsonNode? a, string k) => (a as JsonObject)?[k]?.ToString().Trim() ?? "";

    /// <summary>The task described by the model, or what is wrong with it.</summary>
    public static (ScheduledTask? Task, string Error) Read(JsonNode? args, Session s, DateTime now)
    {
        var prompt = Str(args, "prompt");
        if (prompt == "") return (null, "Erreur : « prompt » est vide.");
        var name = Str(args, "name");
        if (name == "") name = prompt;
        var t = new ScheduledTask
        {
            Name = name.Length > 80 ? name[..80] : name, Prompt = prompt, Cwd = s.Worktree != "" ? s.WorktreeRoot : s.Cwd, Model = s.Model, Mode = "agent",
            Kind = Str(args, "kind"), CreatedAt = new DateTimeOffset(now).ToUnixTimeMilliseconds(),
        };
        if (t.Kind is not ("daily" or "weekdays" or "weekly" or "once" or "interval")) return (null, "Erreur : « kind » doit être daily, weekdays, weekly, once ou interval.");
        if (t.Kind == "interval")
        {
            if (!int.TryParse(Str(args, "every_hours"), out var n) || n is < 1 or > 168) return (null, "Erreur : « every_hours » doit être entre 1 et 168.");
            t.EveryHours = n;
            return (t, "");
        }
        if (!TimeOnly.TryParseExact(Str(args, "time"), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return (null, "Erreur : « time » doit être au format HH:MM.");
        t.Time = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (t.Kind == "weekly")
        {
            t.Days = ((args as JsonObject)?["days"] as JsonArray ?? new()).Select(d => Array.IndexOf(DayNames, d?.ToString().ToLowerInvariant())).Where(d => d >= 0).Distinct().OrderBy(d => d).ToList();
            if (t.Days.Count == 0) return (null, "Erreur : « days » est vide.");
        }
        if (t.Kind == "once")
        {
            if (!DateOnly.TryParseExact(Str(args, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return (null, "Erreur : « date » doit être au format AAAA-MM-JJ.");
            t.Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (Scheduler.Next(t, now) == null) return (null, $"Erreur : cette date est déjà passée. Il est {now:yyyy-MM-dd HH:mm}.");
        }
        return (t, "");
    }

    public static string Add(ScheduledTask t)
    {
        var st = Store.Instance.Settings;
        if (st.Tasks.Count >= MaxTasks) return "Erreur : trop de tâches programmées, l'utilisateur doit en supprimer une.";
        Store.Instance.ChangeSettings(s => s.Tasks = [.. s.Tasks, t]); // a new list: the scheduler may be reading the other one
        return $"Tâche créée. Prochaine exécution : {Scheduler.Next(t, DateTime.Now):yyyy-MM-dd HH:mm}. Elle ne tourne que si CAMRA est ouvert, et demandera son accord à l'utilisateur avant d'écrire ou de lancer une commande. " +
               "Il peut la modifier dans Réglages, Tâches programmées.";
    }
}
