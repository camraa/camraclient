using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>What a job has spent, in tokens of the balance, and the most it may spend. Shared by the agents of a team.</summary>
public sealed class SpendCap
{
    public long Max { get; set; }       // 0 = no limit, only counted
    public long Spent { get; set; }
    public bool Hit { get; set; }       // a call was refused: the user must say to go on
    long _held;                         // calls still running
    double _scale = 1;                  // how much the last call cost more than guessed

    /// <summary>Before a call. The agents of a team call at the same time: what the others are about to spend counts too.</summary>
    public long Take(long guess)
    {
        lock (this)
        {
            guess = (long)(guess * _scale);
            if (Max > 0 && Spent + _held + guess > Max) { Hit = true; throw new CapReached(this, guess); }
            _held += guess;
            return guess;
        }
    }

    /// <summary>After it: <paramref name="held"/> is what Take returned.</summary>
    public void Give(long held, long real)
    {
        lock (this)
        {
            _held -= held;
            Spent += real;
            if (held > 0 && real > 0) _scale = Math.Clamp(_scale * real / held, 1, 3);
        }
    }

    /// <summary>The user goes on: as much again.</summary>
    public void Renew()
    {
        lock (this) if (Hit) (Spent, Hit) = (0, false);
    }
}

public sealed class CapReached(SpendCap cap, long needed) : Exception("Plafond de dépense atteint.")
{
    public SpendCap Cap => cap;
    public long Needed => needed;
}

/// <summary>
/// Spending limit of a task: /goal and /swarm have their own, chosen at the start; any other message has the one of the settings.
/// The cost of a call is guessed before it is made, so the agent stops before the limit and not after. Only the length of an answer is unknown.
/// </summary>
public static class Budget
{
    public const long Min = 500_000;    // below, not even a few calls of a long conversation
    const int Answer = 1500;

    /// <summary>Tokens of the balance for one token. Same values as RATES in models.js (BudgetTests).</summary>
    internal static double Rate(string model) => model == "camra-gpt" ? 4.2 : 3.5;

    /// <summary>Hidden instructions billed at each call (measured on 23/12/2026).</summary>
    internal static int Hidden(string model) => model == "camra-gpt" ? 27_000 : 42_000;

    public static long Cost(string model, long tokens) => (long)(tokens * Rate(model));

    internal static long Guess(JsonObject payload)
    {
        var model = payload["model"]?.ToString() ?? "";
        long sent = (payload["messages"] as JsonArray ?? []).Sum(m => (long)Agent.Estimate(m)) + Agent.Estimate(payload["tools"]);
        return Cost(model, Hidden(model) + sent + Answer);
    }

    public static SpendCap New(long max) => max is 0 or >= Min ? new SpendCap { Max = max } : throw new Exception("Plafond trop bas : 500 000 tokens au moins.");

    /// <summary>A model call paid by a job. Throws CapReached, without calling, when it could go over the limit.</summary>
    internal static async Task<ChatResult> Ask(SpendCap? cap, JsonObject payload, Action<string> onText, Action<string> onReasoning, CancellationToken ct)
    {
        if (cap == null) return await ApiClient.StreamChat(payload, onText, onReasoning, ct);
        var held = cap.Take(Guess(payload));
        var real = held; // stopped or cut on the way: it is billed, and nobody says how much
        try
        {
            var r = await ApiClient.StreamChat(payload, onText, onReasoning, ct);
            if (r.PromptTokens + r.CompletionTokens > 0) real = Cost(payload["model"]!.ToString(), r.PromptTokens + r.CompletionTokens);
            return r;
        }
        catch (ApiException ex) when (ex.Status is >= 400 and < 500) { real = 0; throw; }
        finally { cap.Give(held, real); }
    }
}
