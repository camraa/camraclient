namespace CamraClient;

/// <summary>
/// "Toujours autoriser" for commands: a rule is one exact command, or a prefix ending with " *" ("npm run *"), and only holds in
/// the project folder where it was given (Settings.CommandRules). A prefix never covers a command that chains, redirects or
/// expands something (; | &amp; $( ` { > …): that one is always asked. Turns asked from camra.fr never use these rules (Agent.cs).
/// </summary>
public static class Permissions
{
    const string Special = ";|&`$(){}<>@#\"'“”„‘’‚‛";

    // these run whatever follows them: "python *" would allow everything
    static readonly HashSet<string> NoPrefix = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell", "pwsh", "cmd", "bash", "sh", "wsl", "python", "python3", "py", "node", "deno", "bun", "bunx", "npx", "ruby", "perl", "php",
        "iex", "invoke-expression", "invoke-command", "icm", "start", "start-process", "saps", "remove-item", "rm", "ri", "del", "erase", "rd", "rmdir",
        "move-item", "mv", "mi", "move", "copy-item", "cp", "copy", "cpi", "set-content", "sc", "add-content", "ac", "out-file", "new-item", "ni", "clear-content", "clc",
        "rename-item", "ren", "rni", "reg", "schtasks", "net", "sudo", "runas", "ssh", "scp", "curl", "wget", "iwr", "irm", "invoke-webrequest", "invoke-restmethod",
        "format-volume", "diskpart", "bcdedit", "mshta", "rundll32", "regsvr32", "wscript", "cscript", "wmic", "msiexec", "taskkill", "stop-process", "kill", "spps",
        "set-executionpolicy", "import-module", "ipmo", "foreach-object", "where-object", "forfiles", "xcopy", "robocopy", "docker", "kubectl",
    };

    // same idea for the commands of macOS and Linux
    static readonly HashSet<string> NoPrefixUnix = new(StringComparer.OrdinalIgnoreCase)
    {
        "zsh", "fish", "dash", "ksh", "eval", "exec", "source", "command", "builtin", "env", "xargs", "find", "time", "nohup", "nice", "timeout", "watch",
        "awk", "sed", "tee", "dd", "ln", "chmod", "chown", "doas", "su", "osascript", "open", "launchctl", "systemctl", "crontab", "at", "pkill", "killall", "rsync", "make",
    };

    static bool Simple(string c) => c.Length < 2000 && c.IndexOfAny(Special.ToCharArray()) < 0 && !c.Any(ch => char.IsControl(ch) || ch is '\u2028' or '\u2029');

    /// <summary>The rules offered for a command: the command itself, then "two first words *" when that is safe enough.</summary>
    public static List<string> Suggest(string command)
    {
        command = command.Trim();
        var list = new List<string>();
        if (command == "" || command.EndsWith(" *", StringComparison.Ordinal)) return list; // would read as a prefix
        list.Add(command);
        if (!Simple(command)) return list;
        var w = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // the program must be a plain name (not a path or .\script) and the second word a sub-command, not an option or a path
        if (w.Length < 2 || !w[0].All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_') || NoPrefix.Contains(w[0]) || !OperatingSystem.IsWindows() && NoPrefixUnix.Contains(w[0])
            || !w[1].All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or ':') || w[1][0] == '-' || w[1] is "exec" or "x" or "dlx" or "config") return list;
        list.Add($"{w[0]} {w[1]} *");
        return list;
    }

    public static bool Matches(string rule, string command)
    {
        command = command.Trim();
        if (rule == "" || command == "") return false;
        if (!rule.EndsWith(" *", StringComparison.Ordinal)) return rule == command;
        var prefix = rule[..^2];
        return Simple(command) && (command == prefix || command.StartsWith(prefix + " ", StringComparison.Ordinal));
    }

    static string Folder(string cwd) { var f = cwd.Trim().TrimEnd('\\', '/'); return OperatingSystem.IsLinux() ? f : f.ToLowerInvariant(); }

    public static bool Allowed(string cwd, string command)
    {
        lock (Store.Instance.Settings.CommandRules)
            return Store.Instance.Settings.CommandRules.Any(r => Folder(r.Cwd) == Folder(cwd) && Matches(r.Rule, command));
    }

    /// <summary>Keeps a rule for this folder. Only one of the rules offered for this very command is accepted.</summary>
    public static bool Add(string cwd, string rule, string command)
    {
        if (!Suggest(command).Contains(rule)) return false;
        var rules = Store.Instance.Settings.CommandRules;
        lock (rules)
        {
            if (rules.Any(r => Folder(r.Cwd) == Folder(cwd) && r.Rule == rule)) return true;
            rules.Add(new CommandRule { Cwd = cwd, Rule = rule });
        }
        Store.Instance.SaveSettings();
        return true;
    }
}
