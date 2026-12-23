using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Events waiting to go to camra.fr (Remote.cs). A failed request puts its events back, and a site that restarted gets the
/// running turns and the requests still without an answer again: a lost approval would leave the agent waiting for ever.
/// </summary>
public sealed class RemoteOutbox
{
    const int Max = 5000;
    readonly object _lock = new();
    readonly LinkedList<JsonObject> _queue = new();
    readonly HashSet<string> _turns = new();                 // turns running now
    readonly Dictionary<string, JsonObject> _asks = new();   // "session:call" -> approval or question without an answer
    JsonArray? _sending;

    static string Str(JsonNode? n) => n?.ToString() ?? "";
    static string Session(JsonNode? e) => Str(e?["data"]?["sessionId"]);
    static bool IsText(JsonNode? e) => Str(e?["ev"]) is "msg.delta" or "msg.reasoning";

    /// <param name="online">false: the text being written is dropped (the whole message follows), the rest waits.</param>
    public void Add(string ev, JsonNode? data, bool online = true)
    {
        var e = new JsonObject { ["ev"] = ev, ["data"] = data };
        lock (_lock)
        {
            var sid = Session(e);
            switch (ev)
            {
                case "turn.start": _turns.Add(sid); break;
                case "turn.end":
                    _turns.Remove(sid);
                    foreach (var k in _asks.Keys.Where(k => k.StartsWith(sid + ":")).ToList()) _asks.Remove(k);
                    break;
                case "tool.approval" or "tool.question": _asks[sid + ":" + Str(data?["callId"])] = e; break;
                case "tool.running": _asks.Remove(sid + ":" + Str(data?["callId"])); break;
                case "msg.append": _asks.Remove(sid + ":" + Str(data?["message"]?["tool_call_id"])); break;
            }
            if (!online && IsText(e)) return;
            _queue.AddLast(e);
            if (_queue.Count > Max) _queue.RemoveFirst();
        }
    }

    /// <summary>Ends a turn that the site saw start, without saying anything else about it.</summary>
    public void End(string sid)
    {
        lock (_lock) if (_turns.Contains(sid)) Add("turn.end", new JsonObject { ["sessionId"] = sid });
    }

    /// <summary>The next events to send (null = none). <see cref="Sent"/> or <see cref="Retry"/> must follow.</summary>
    public JsonArray? Take(int max)
    {
        lock (_lock)
        {
            if (_queue.Count == 0) return null;
            _sending = new JsonArray();
            while (_sending.Count < max && _queue.First is { } n) { _queue.RemoveFirst(); _sending.Add(n.Value.DeepClone()); }
            return _sending;
        }
    }

    public void Sent() { lock (_lock) _sending = null; }

    public void Retry()
    {
        lock (_lock)
        {
            foreach (var e in (_sending ?? new JsonArray()).Reverse())
                if (!IsText(e)) _queue.AddFirst((JsonObject)e!.DeepClone()); // text sent twice would show twice
            _sending = null;
        }
    }

    /// <summary>Turns that the site must not consider dead: running, or whose end it has not received yet.</summary>
    public JsonArray Running()
    {
        lock (_lock)
        {
            var ends = _queue.Concat<JsonNode?>(_sending ?? new JsonArray()).Where(e => Str(e?["ev"]) == "turn.end").Select(Session);
            return new JsonArray(_turns.Concat(ends).Distinct().Select(x => JsonValue.Create(x)).ToArray());
        }
    }

    /// <summary>The site restarted: what it needs to show the turns in progress.</summary>
    public void Resend()
    {
        lock (_lock)
        {
            foreach (var sid in _turns.Where(sid => !_queue.Any(e => Str(e["ev"]) == "turn.start" && Session(e) == sid)).ToList())
                _queue.AddLast(new JsonObject { ["ev"] = "turn.start", ["data"] = new JsonObject { ["sessionId"] = sid } });
            foreach (var e in _asks.Values.Where(e => !_queue.Contains(e)).ToList())
                _queue.AddLast((JsonObject)e.DeepClone());
        }
    }

    public void Clear()
    {
        lock (_lock) { _queue.Clear(); _turns.Clear(); _asks.Clear(); _sending = null; }
    }
}
