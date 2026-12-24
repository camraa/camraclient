using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>What differs between Windows, macOS and Linux outside the window itself.</summary>
public static class Platform
{
    /// <summary>The shell of the agent and of the terminal, as it is named to the model.</summary>
    public static string Shell => OperatingSystem.IsWindows() ? "PowerShell" : Path.GetFileName(UnixShell);
    public static string UnixShell { get; } = OperatingSystem.IsMacOS() ? "/bin/zsh" : File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";

    public static string Os => (OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux") + $" ({Environment.OSVersion.VersionString})";

    static void Open(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    public static void OpenFolder(string path)
    {
        if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"\"{path}\"");
        else Open(OperatingSystem.IsMacOS() ? "open" : "xdg-open", path);
    }

    /// <summary>Shows a file in Explorer or Finder; Linux has no common way to select it, so its folder opens.</summary>
    public static void RevealFile(string file)
    {
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS()) Open("open", "-R", file);
        else Open("xdg-open", Path.GetDirectoryName(file)!);
    }

    /// <summary>Opens a document in the program the user chose for it.</summary>
    public static void OpenFile(string file)
    {
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        else Open(OperatingSystem.IsMacOS() ? "open" : "xdg-open", file);
    }

    public static void EditFile(string file)
    {
        if (OperatingSystem.IsMacOS()) { Open("open", "-t", file); return; } // the default text editor
        if (OperatingSystem.IsLinux()) { Open("xdg-open", file); return; }
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true }); }
    }

    public static void OpenTerminal(string cwd)
    {
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{cwd}\"") { UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = cwd, UseShellExecute = true }); }
            return;
        }
        if (OperatingSystem.IsMacOS()) { Open("open", "-a", "Terminal", cwd); return; }
        foreach (var t in new[] { "x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "xterm" })
            if (McpConfig.Find(t) is { } exe) { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = cwd, UseShellExecute = false })?.Dispose(); return; }
        throw new Exception("Aucun terminal trouvé.");
    }

    /// <summary>
    /// An app opened from the Dock or the applications menu gets a bare PATH: without the one of the user's own shell, git, node
    /// or brew programs would not be found. Asked once at start; nothing to do when CAMRA is started from a terminal.
    /// </summary>
    public static void LoadUserPath()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("TERM") is { Length: > 0 }) return;
        try
        {
            var shell = Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s && File.Exists(s) ? s : UnixShell;
            var psi = new ProcessStartInfo(shell) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            // the marks: a profile may print something too. "env" and not $PATH: fish writes it differently
            foreach (var a in new[] { "-i", "-l", "-c", "echo __camra__; /usr/bin/env; echo __camra__" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var text = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!text.Wait(TimeSpan.FromSeconds(5))) { p.Kill(true); return; }
            if (UserPath(text.Result) is { } path) Environment.SetEnvironmentVariable("PATH", path);
        }
        catch { } // the PATH of the system stays
    }

    internal static string? UserPath(string output)
    {
        var parts = output.Split("__camra__");
        return parts.Length < 3 ? null : parts[1].Split('\n').FirstOrDefault(l => l.StartsWith("PATH=/", StringComparison.Ordinal))?[5..].Trim();
    }
}

/// <summary>
/// The user's environment variables on macOS and Linux, where the system has no place for them: they are kept in
/// ~/.config/camra/env.sh (readable by the user only), which the shell's start file reads.
/// </summary>
public static class ShellEnv
{
    const string Line = "[ -f ~/.config/camra/env.sh ] && . ~/.config/camra/env.sh # CAMRA";

    public static string FilePath(string home) => Path.Combine(home, ".config", "camra", "env.sh");

    static Dictionary<string, string> Read(string home)
    {
        var res = new Dictionary<string, string>();
        if (File.Exists(FilePath(home)))
            foreach (Match m in Regex.Matches(File.ReadAllText(FilePath(home)), @"^export (\w+)='(.*)'$", RegexOptions.Multiline))
                res[m.Groups[1].Value] = m.Groups[2].Value.Replace(@"'\''", "'");
        return res;
    }

    public static string Get(string home, string name) => Read(home).GetValueOrDefault(name, "");

    public static void Set(string home, string name, string? value)
    {
        var all = Read(home);
        if (value == null) all.Remove(name); else all[name] = value;
        PrivateFile.Write(FilePath(home), Encoding.UTF8.GetBytes(string.Concat(all.Select(kv => $"export {kv.Key}='{kv.Value.Replace("'", @"'\''")}'\n"))));
        foreach (var rc in new[] { ".zshrc", ".bashrc" })
        {
            var f = Path.Combine(home, rc);
            var text = File.Exists(f) ? File.ReadAllText(f) : "";
            var has = text.Contains(Line, StringComparison.Ordinal);
            if (all.Count == 0 && has) File.WriteAllText(f, text.Replace(Line + "\n", "").Replace(Line, ""));
            else if (all.Count > 0 && !has && (text != "" || rc == (OperatingSystem.IsMacOS() ? ".zshrc" : ".bashrc")))
                File.AppendAllText(f, (text == "" || text.EndsWith('\n') ? "" : "\n") + Line + "\n");
        }
    }
}

/// <summary>A file only this user can read, replaced in one go.</summary>
public static class PrivateFile
{
    public static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.Delete(tmp);
        var o = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var f = new FileStream(tmp, o)) f.Write(data);
        File.Move(tmp, path, true);
    }
}
