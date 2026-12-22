using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace CamraClient;

/// <summary>Commands the agent leaves running (dev server, watch, long build): it reads their output later and stops them.</summary>
public static class Background
{
    const int MaxPerSession = 8;
    const int Keep = Tools.MaxOutput * 2;          // only the end of the output is kept

    sealed class Job
    {
        public string Id = "", Session = "", Command = "";
        public Process P = null!;
        public readonly StringBuilder Out = new();
        public bool Dropped;
        public int? Exit;
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Add(string? line)
        {
            if (line == null) return;
            lock (Out)
            {
                Out.Append(line.Length > 5000 ? line[..5000] : line).Append('\n');
                if (Out.Length > Keep) { Out.Remove(0, Out.Length - Keep / 2); Dropped = true; }
            }
        }
        /// <summary>What was printed since the last reading.</summary>
        public string Take()
        {
            lock (Out)
            {
                var t = (Dropped ? "[début de la sortie non gardé]\n" : "") + Out;
                Out.Clear();
                Dropped = false;
                return t.Length <= Tools.MaxOutput ? t : "[début de la sortie non gardé]\n" + t[^Tools.MaxOutput..];
            }
        }
    }

    static readonly ConcurrentDictionary<string, Job> Jobs = new();

    static Background() => AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll();

    static string State(Job j) => j.Exit is int e ? $"[terminée, code de sortie {e}]" : "[toujours en cours]";

    static Job? Find(string id, string session) => Jobs.TryGetValue(id.Trim(), out var j) && j.Session == session ? j : null;

    public static async Task<string> Start(string command, string cwd, string session, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command)) return "Erreur : commande vide.";
        if (Jobs.Values.Count(x => x.Session == session && x.Exit == null) >= MaxPerSession) return "Erreur : trop de commandes en arrière-plan, arrêtes-en une avec stop_command.";
        var j = new Job { Session = session, Command = command, P = new Process { StartInfo = Tools.ShellInfo(command, ref cwd), EnableRaisingEvents = true } };
        j.P.OutputDataReceived += (_, e) => j.Add(e.Data);
        j.P.ErrorDataReceived += (_, e) => j.Add(e.Data);
        j.P.Start();
        j.Id = Tools.Register(j.P, command, cwd, session, "agent");
        Jobs[j.Id] = j;
        j.P.StandardInput.Close();
        j.P.BeginOutputReadLine();
        j.P.BeginErrorReadLine();
        _ = Task.Run(async () =>
        {
            try { await j.P.WaitForExitAsync(); j.Exit = j.P.ExitCode; } catch { j.Exit ??= -1; }
            Tools.Unregister(j.Id);
            j.Done.TrySetResult();
            // finished: the agent can still read the end for an hour
            _ = Task.Delay(TimeSpan.FromHours(1)).ContinueWith(_ => { if (Jobs.TryRemove(j.Id, out var x)) x.P.Dispose(); });
        });
        // a command that fails at once says so right away
        await Task.WhenAny(j.Done.Task, Task.Delay(3000, ct));
        return $"Commande lancée en arrière-plan (id {j.Id}). Lis la suite avec command_output, arrête-la avec stop_command.\n{j.Take()}{State(j)}";
    }

    public static async Task<string> Output(string id, string session, int wait, CancellationToken ct)
    {
        if (Find(id, session) is not { } j) return "Erreur : aucune commande en arrière-plan avec cet id.";
        if (wait > 0 && j.Exit == null) await Task.WhenAny(j.Done.Task, Task.Delay(TimeSpan.FromSeconds(Math.Min(wait, 300)), ct));
        ct.ThrowIfCancellationRequested();
        var t = j.Take();
        return (t == "" ? "(rien de nouveau)\n" : t) + State(j);
    }

    public static async Task<string> Stop(string id, string session)
    {
        if (Find(id, session) is not { } j) return "Erreur : aucune commande en arrière-plan avec cet id.";
        if (j.Exit == null)
        {
            try { j.P.Kill(true); } catch { }
            await Task.WhenAny(j.Done.Task, Task.Delay(5000));
        }
        return "Commande arrêtée.\n" + j.Take() + State(j);
    }

    /// <summary>Commands still running in a conversation, for the system prompt.</summary>
    public static string List(string session) =>
        string.Join("\n", Jobs.Values.Where(j => j.Session == session && j.Exit == null).Select(j => $"- {j.Id} : {(j.Command.Length > 200 ? j.Command[..200] + "…" : j.Command)}"));

    public static void StopSession(string session) { foreach (var j in Jobs.Values.Where(j => j.Session == session && j.Exit == null)) try { j.P.Kill(true); } catch { } }
    public static void StopAll() { foreach (var j in Jobs.Values.Where(j => j.Exit == null)) try { j.P.Kill(true); } catch { } }
}
