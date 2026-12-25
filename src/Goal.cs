using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>A goal of a conversation, kept with it (Session.Goal).</summary>
public sealed class GoalJob
{
    public string Text { get; set; } = "";
    public string State { get; set; } = "active";   // active (only while the agent works) | paused | blocked | done
    public string Why { get; set; } = "";           // paused: "" (by the user), limit, budget, idle, error
    public string Note { get; set; } = "";          // blocked: what is missing; done: what was done
    public int Calls { get; set; }                  // model calls since the start or the last limit
    public int MaxCalls { get; set; }
    public bool Files { get; set; }                 // the files of the project may be changed without asking
    public SpendCap Cap { get; set; } = new();      // what it spent, and may spend
    public int Start { get; set; }                  // number of messages when it started
}

/// <summary>
/// /goal: the agent works on its own, answer after answer, until it says with update_goal that the goal is reached or that
/// something only the user can solve blocks it. An answer that stops without saying it is sent back to work. It never works for
/// nothing: a number of model calls and a spending limit (Budget.cs) chosen at the start, and a pause when it stops several times without doing anything.
/// Permissions stay the usual ones. Any stop (button, error, app closed) is a pause: the user resumes when they want.
/// </summary>
public static class Goals
{
    public const string Tool = "update_goal";
    public static readonly int[] Limits = [30, 60, 120];
    const int MaxText = 8000, MaxIdle = 2;

    public static bool Active(Session s) => s.Mode == "agent" && s.Goal is { State: "active" } && !Guided.Active(s);

    public static void Start(Session s, string text, int max, bool files, long cap = 0)
    {
        if (s.Private || s.Work) throw new Exception("Pas dans une conversation privée ni en mode Travail : ouvre une nouvelle conversation.");
        if (string.IsNullOrEmpty(s.Cwd) || !Directory.Exists(s.Cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
        text = text.Trim();
        if (text == "") throw new Exception("Écris l'objectif.");
        if (text.Length > MaxText) throw new Exception("Objectif trop long (8 000 caractères au plus).");
        if (!Limits.Contains(max)) throw new Exception("Limite inconnue.");
        if (Guided.Active(s)) throw new Exception("Quitte d'abord le parcours en cours.");
        s.Mode = "agent";
        s.Goal = new GoalJob { Text = text, MaxCalls = max, Files = files, Cap = Budget.New(cap), Start = s.Messages.Count };
    }

    public static void Resume(Session s)
    {
        if (s.Goal is not { State: not "done" } g) throw new Exception("Aucun objectif à reprendre.");
        if (Guided.Active(s)) throw new Exception("Quitte d'abord le parcours en cours.");
        if (g.Calls >= g.MaxCalls) g.Calls = 0; // the user accepts as many calls again
        if (g.Why == "budget") g.Cap.Renew();   // idem: as much again
        s.Mode = "agent";
        (g.State, g.Why, g.Note) = ("active", "", "");
    }

    /// <summary>The conversation was cut before message <paramref name="index"/> (Rewind.cs).</summary>
    public static void Rewound(Session s, int index)
    {
        if (s.Goal is not { } g) return;
        if (index <= g.Start) s.Goal = null;
        else (g.State, g.Why, g.Note) = ("paused", "", "");
    }

    /// <summary>For the screen.</summary>
    public static JsonObject? Shown(Session s) => s.Goal is not { } g ? null : new JsonObject
    {
        ["text"] = g.Text, ["state"] = g.State, ["why"] = g.Why, ["note"] = g.Note, ["calls"] = g.Calls, ["max"] = g.MaxCalls, ["spent"] = g.Cap.Spent, ["cap"] = g.Cap.Max,
    };

    /// <summary>Tokens before the model's rate, if every call of a limit is used. Rough, rather too high than too low.</summary>
    public static JsonObject Estimate(Session s, string model)
    {
        long talk = Agent.Estimate(JsonValue.Create(s.Summary));
        lock (s) for (int i = Math.Min(s.SummaryUpTo, s.Messages.Count); i < s.Messages.Count; i++) talk += Agent.Estimate(s.Messages[i]);
        long room = Agent.Threshold(); // beyond, the conversation is summarized
        return new JsonObject(Limits.Select(n => KeyValuePair.Create(n.ToString(), (JsonNode?)(n * (Guided.PerCall(model) + Math.Min(room, talk + 700L * n))))));
    }

    // ------------------------------------------------------------------ what the model sees

    public static void AddTools(JsonArray defs, Session s)
    {
        if (!Active(s)) return;
        // each of its calls counts too: not when few of them are left
        if (s.Goal!.MaxCalls - s.Goal.Calls < Agent.SubSteps)
            foreach (var d in defs.Where(d => d?["function"]?["name"]?.ToString() == "run_subagent").ToList()) defs.Remove(d);
        defs.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Tool,
                ["description"] = "Say that the user's goal is reached, or that only the user can unblock it. The work stops there. Do not call it for anything else.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["status"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("done", "blocked") },
                        ["note"] = new JsonObject { ["type"] = "string", ["description"] = "In the user's language, Markdown. done: what was done, how it was checked, what is left. blocked: what blocks, what was tried, what the user must do or answer." },
                    },
                    ["required"] = new JsonArray("status", "note"),
                },
            },
        });
    }

    public static string Prompt(Session s) => !Active(s) ? "" :
        $"\nOBJECTIF de l'utilisateur, à atteindre en autonomie :\n{s.Goal!.Text}\n" +
        $"Avance étape par étape sans t'arrêter pour rendre compte ni demander si tu dois continuer. Vérifie toi-même le résultat (build, tests, relecture) avant d'annoncer qu'il est atteint, puis appelle {Tool} avec done. " +
        $"Si tu ne peux vraiment pas avancer sans l'utilisateur (accès, information, choix qui change le résultat, action refusée), appelle {Tool} avec blocked. N'annonce jamais done pour un travail incomplet. " +
        $"Chaque réponse de ta part coûte cher : regroupe tes actions. Il t'en reste {Math.Max(1, s.Goal.MaxCalls - s.Goal.Calls)}, ensuite le travail est mis en pause.\n";

    // ------------------------------------------------------------------ one turn

    /// <summary>What happens between two messages of the user. Without a goal, it does nothing.</summary>
    public sealed class Turn(Session s)
    {
        int _idle;

        /// <summary>Said to be reached in this turn: the project's tests may still say otherwise.</summary>
        public bool Claimed { get; private set; }
        public bool Ended => s.Goal is { State: "done" or "blocked" } && _said;
        bool _said;

        static void Pause(GoalJob g, string why) => (g.State, g.Why) = ("paused", why);

        /// <summary>Before a model call. False = the limit is reached, the goal is paused.</summary>
        public bool Next()
        {
            if (!Active(s)) return true;
            if (s.Goal!.Calls >= s.Goal.MaxCalls) { Pause(s.Goal, "limit"); return false; }
            s.Goal.Calls++;
            return true;
        }

        /// <summary>The call that Next just counted would go over the spending limit: it was not made.</summary>
        public void Capped()
        {
            if (!Active(s)) return;
            s.Goal!.Calls--;
            Pause(s.Goal, "budget");
        }

        public void Count(int calls) { if (s.Goal is { } g && Active(s)) g.Calls += calls; }

        /// <summary>The answer stopped without a word about the goal. False = it did so too many times, the goal is paused.</summary>
        public bool Again()
        {
            if (++_idle <= MaxIdle) return true;
            Pause(s.Goal!, "idle");
            return false;
        }

        public void Worked() => _idle = 0;

        public (string Text, JsonObject Shown) Update(JsonNode args, bool auto)
        {
            var g = s.Goal!;
            var note = args["note"]?.ToString().Trim() ?? "";
            if (note.Length > MaxText) note = note[..MaxText] + "…";
            var status = auto ? "" : args["status"]?.ToString();
            if (status is not ("done" or "blocked"))
                return ($"L'objectif n'est pas encore annoncé comme atteint. Continue le travail. S'il est vraiment atteint et vérifié, appelle {Tool} avec done ; si seul l'utilisateur peut débloquer la suite, avec blocked.",
                    new JsonObject { ["state"] = "continue" });
            (g.State, g.Why, g.Note) = (status, "", note);
            _said = true;
            Claimed = status == "done";
            return (status == "done" ? "Objectif annoncé comme atteint." : "Travail arrêté : l'utilisateur va répondre.", new JsonObject { ["state"] = status, ["note"] = note });
        }

        /// <summary>The project's tests failed after "done".</summary>
        public void Reopen()
        {
            if (!Claimed || s.Goal is not { } g) return;
            (g.State, g.Note) = ("active", "");
            Claimed = _said = false;
        }

        /// <summary>The turn is over: a goal is only active while the agent works on it.</summary>
        public void Close(string? error)
        {
            if (s.Goal is { State: "active" } g) Pause(g, error is null or "Arrêté." ? "" : "error");
        }
    }
}
