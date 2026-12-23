using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Plan mode: the agent explores without changing anything, then hands over its plan with submit_plan. The turn waits:
/// the user approves it (as it is, or corrected by hand) and the same turn goes on in Agent mode, or asks for changes.
/// An approved plan has no storage of its own: it is the tool result that carries plan.decision = "approve".
/// </summary>
public static class Plan
{
    public const string Tool = "submit_plan";
    const int MaxPlan = 20000;

    /// <summary>A turn asked from camra.fr cannot be approved there: it writes its plan as a normal answer, as before.</summary>
    public static bool CanSubmit(Session s, bool remote) => s.Mode == "plan" && !remote;

    public static void AddTools(JsonArray defs, Session s, bool remote)
    {
        if (!CanSubmit(s, remote)) return;
        defs.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Tool,
                ["description"] = "Show your finished plan to the user and wait for their decision. If they approve it, you can then change files and run commands to carry it out.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["plan"] = new JsonObject { ["type"] = "string", ["description"] = "The whole plan in Markdown, in the user's language: numbered steps, files to change, checks to run, risks" },
                    },
                    ["required"] = new JsonArray("plan"),
                },
            },
        });
    }

    public static string Prompt(Session s, bool remote)
    {
        if (s.Mode == "plan")
            return CanSubmit(s, remote)
                ? "N'exécute rien. Quand le plan est prêt, présente-le avec submit_plan (sans le répéter dans ta réponse) : l'utilisateur le valide, le corrige ou demande des changements, puis tu l'exécutes toi-même. " +
                  "Si la demande est une simple question, réponds sans plan.\n"
                : "N'exécute rien : l'utilisateur validera le plan, puis le fera exécuter en mode Agent.\n";
        // approved, then cut out of the messages by a checkpoint
        List<JsonNode?> old;
        lock (s) old = s.Messages.ToList();
        return s.Mode == "agent" && Approved(old, out var at) is { } plan && at < s.SummaryUpTo
            ? "Dernier plan validé par l'utilisateur dans cette conversation :\n" + plan + "\n"
            : "";
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";

    public static string Text(JsonNode? args) => Cut(((args as JsonObject)?["plan"]?.ToString() ?? "").Trim(), MaxPlan);

    public static bool IsApproval(JsonObject? answer) => answer?["decision"]?.ToString() is "approve" or "approve_edits";

    /// <summary>The user's decision ({decision, plan, note}) as text for the model, and as {text, decision, note, edited} for the screen.</summary>
    public static (string Text, JsonObject Shown) Result(string plan, JsonObject? answer)
    {
        var note = Cut((answer?["note"]?.ToString() ?? "").Trim(), 4000);
        var ok = IsApproval(answer);
        var final = ok && answer!["plan"]?.ToString().Trim() is { Length: > 0 } p ? Cut(p, MaxPlan) : plan;
        var edited = final != plan;
        var sb = new StringBuilder();
        if (ok)
        {
            sb.Append("L'utilisateur a validé le plan. Tu es maintenant en mode AGENT : exécute-le étape par étape, vérifie ton travail (build, tests), puis résume ce qui a été fait.");
            if (edited) sb.Append("\nIl l'a corrigé. Suis cette version :\n").Append(final);
            if (note != "") sb.Append("\nSa remarque : ").Append(note);
        }
        else
            sb.Append("L'utilisateur n'a pas validé le plan. ").Append(note != "" ? "Changements demandés : " + note : "Demande-lui ce qu'il veut changer.")
              .Append("\nTu es toujours en mode PLAN. Présente le plan corrigé avec submit_plan.");
        return (sb.ToString(), new JsonObject { ["text"] = final, ["decision"] = ok ? "approve" : "revise", ["note"] = note, ["edited"] = edited });
    }

    /// <summary>The last approved plan and the message that holds it (-1 = none).</summary>
    internal static string? Approved(IReadOnlyList<JsonNode?> messages, out int index)
    {
        for (index = messages.Count - 1; index >= 0; index--)
            if ((messages[index] as JsonObject)?["plan"] is JsonObject p && p["decision"]?.ToString() == "approve")
                return p["text"]?.ToString() ?? "";
        return null;
    }
}
