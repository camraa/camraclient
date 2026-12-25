using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

// What src/ takes from Windows, for macOS and Linux: same names and same members, so that the shared code does not change.
namespace CamraClient;

public enum DataProtectionScope { CurrentUser }

/// <summary>
/// Stands for Windows DPAPI: AES-GCM with a random key kept in the data folder. Like DPAPI, it keeps the secrets out of
/// settings.json for someone who gets that file, not from another program of the same user. The folder itself is closed to
/// the other users of the computer (Program.Main).
/// </summary>
static class ProtectedData
{
    static readonly Lazy<byte[]> Key = new(() =>
    {
        var f = Path.Combine(Store.Instance.DataDir, "key");
        if (!File.Exists(f)) PrivateFile.Write(f, RandomNumberGenerator.GetBytes(32));
        return File.ReadAllBytes(f);
    });

    public static byte[] Protect(byte[] data, byte[]? entropy, DataProtectionScope scope)
    {
        var res = new byte[12 + 16 + data.Length]; // nonce, tag, text
        RandomNumberGenerator.Fill(res.AsSpan(0, 12));
        using var aes = new AesGcm(Key.Value, 16);
        aes.Encrypt(res.AsSpan(0, 12), data, res.AsSpan(28), res.AsSpan(12, 16));
        return res;
    }

    public static byte[] Unprotect(byte[] data, byte[]? entropy, DataProtectionScope scope)
    {
        if (data.Length < 28) throw new CryptographicException();
        var res = new byte[data.Length - 28];
        using var aes = new AesGcm(Key.Value, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), res);
        return res;
    }
}

/// <summary>One window per data folder: a second launch brings the first one to the front.</summary>
public static class SingleInstance
{
    static FileStream? _lock;
    static FileSystemWatcher? _watcher;
    static string LockFile => Path.Combine(Store.Instance.DataDir, "instance.lock");
    const string ShowFile = "instance.show";

    public const string AfterUpdate = "--after-update";

    public static bool Acquire(TimeSpan wait = default)
    {
        for (var end = DateTime.UtcNow + wait; ; Thread.Sleep(200))
        {
            try { _lock = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; } // freed by the system if CAMRA dies
            catch (IOException) when (DateTime.UtcNow < end) { }
            catch (IOException) { break; }
        }
        try { File.WriteAllText(Path.Combine(Store.Instance.DataDir, ShowFile), ""); } catch { }
        return false;
    }

    public static void Listen(Action onShow)
    {
        File.Delete(Path.Combine(Store.Instance.DataDir, ShowFile));
        _watcher = new FileSystemWatcher(Store.Instance.DataDir, ShowFile);
        _watcher.Created += (_, e) => { try { File.Delete(e.FullPath); onShow(); } catch { } };
        _watcher.EnableRaisingEvents = true;
    }
}

/// <summary>The folder of the app: CAMRA.app on macOS, the folder of the program on Linux.</summary>
public static class AppFolder
{
    static string Exe => Environment.ProcessPath!;
    public static string Root { get; } = Find(Environment.ProcessPath!);

    internal static string Find(string exe)
    {
        var dir = Path.GetDirectoryName(exe)!;
        var app = Path.GetFullPath(Path.Combine(dir, "..", ".."));
        return app.EndsWith(".app", StringComparison.Ordinal) ? app : dir;
    }

    public static bool IsDevBuild => Exe.Contains("/bin/Debug/") || Exe.Contains("/bin/Release/");

    public static void CleanupOld()
    {
        if (UpdateGuard.Pending) return; // the previous version may have to come back
        foreach (var d in new[] { Root + ".old", Root + ".new" })
            try { if (File.Exists(Path.Combine(d, ".camra-update"))) Directory.Delete(d, true); } catch { }
    }

    /// <summary>
    /// Replaces the folder of the app by the one of the archive described by <paramref name="info"/> (.tar.gz with one folder in
    /// it, SHA-256 checked). The previous one stays aside, as *.old, until the new one has opened (UpdateGuard.cs): this program still runs from it.
    /// </summary>
    public static async Task Update(JsonObject info, Action<double>? progress, CancellationToken ct, string? root = null)
    {
        if (root == null && IsDevBuild) throw new Exception("Version de développement.");
        root ??= Root;
        string next = root + ".new", old = root + ".old";
        try
        {
            if (Directory.Exists(next)) Directory.Delete(next, true);
            Directory.CreateDirectory(next);
            await File.WriteAllTextAsync(Path.Combine(next, ".camra-update"), "", ct); // marks the folder as ours (CleanupOld)
        }
        // installed for the whole computer (.deb), or opened from the disk image or the Downloads folder on macOS
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new Exception("CAMRA ne peut pas se remplacer à cet endroit : télécharge la nouvelle version sur https://camra.fr/download/."); }
        try
        {
            var archive = Path.Combine(next, "update.tar.gz");
            await Updater.Fetch(info, archive, progress, ct);
            var content = Path.Combine(next, "content");
            Directory.CreateDirectory(content);
            await using (var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
                await TarFile.ExtractToDirectoryAsync(gz, content, false, ct);
            var dirs = Directory.GetDirectories(content);
            if (dirs.Length != 1) throw new Exception("Mise à jour refusée : archive inattendue.");
            if (Directory.Exists(old)) Directory.Delete(old, true);
            Directory.Move(root, old);
            try { Directory.Move(dirs[0], root); }
            catch { Directory.Move(old, root); throw; } // put the working version back
            await File.WriteAllTextAsync(Path.Combine(old, ".camra-update"), "", CancellationToken.None);
        }
        finally { try { Directory.Delete(next, true); } catch { } }
    }

    /// <summary>The same program in the folder put aside by Update.</summary>
    public static string Kept(string exe) => Find(exe) + ".old" + exe[Find(exe).Length..];

    /// <summary>The folder put aside by Update takes its place again. Called by the program that runs from it.</summary>
    public static void PutBack(string root)
    {
        string bad = root + ".new", old = root + ".old";
        Updater.LoadAll(typeof(AppFolder).Assembly, []); // its own files change place
        if (!Directory.Exists(old)) throw new DirectoryNotFoundException(old);
        if (Directory.Exists(bad)) Directory.Delete(bad, true);
        Directory.Move(root, bad);
        try { Directory.Move(old, root); }
        catch { Directory.Move(bad, root); throw; }
        File.Delete(Path.Combine(root, ".camra-update"));
        File.WriteAllText(Path.Combine(bad, ".camra-update"), ""); // removed at the next start (CleanupOld)
    }
}

/// <summary>Start at login, and the entry in the applications menu on Linux (a Mac app is installed by copying it).</summary>
public static class Installer
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string Xdg(string name, params string[] def) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : Path.Combine([Home, .. def]);
    static string MenuEntry => Path.Combine(Xdg("XDG_DATA_HOME", ".local", "share"), "applications", "camra.desktop");
    static string AutoStartFile => OperatingSystem.IsMacOS()
        ? Path.Combine(Home, "Library", "LaunchAgents", "fr.camra.client.plist")
        : Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "autostart", "camra.desktop");

    public static bool IsDevBuild => AppFolder.IsDevBuild;
    public static bool IsInstalled => true;                 // never offers to copy itself
    public static string Exe => Environment.ProcessPath!;

    public static JsonObject Status() => new()
    {
        ["installed"] = true,
        ["dir"] = AppFolder.Root,
        ["autostart"] = AutoStartEnabled,
        // null: nothing to offer (macOS, or already there with the .deb)
        ["menu"] = OperatingSystem.IsMacOS() || File.Exists("/usr/share/applications/camra.desktop") ? null : File.Exists(MenuEntry),
    };

    public static void Install(bool desktopShortcut)
    {
        if (OperatingSystem.IsMacOS()) return;
        Directory.CreateDirectory(Path.GetDirectoryName(MenuEntry)!);
        File.WriteAllText(MenuEntry, DesktopEntry(Exe, ""));
    }

    public static bool AutoStartEnabled => File.Exists(AutoStartFile);

    public static void SetAutoStart(bool on)
    {
        if (!on) { File.Delete(AutoStartFile); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(AutoStartFile)!);
        File.WriteAllText(AutoStartFile, OperatingSystem.IsMacOS() ? LaunchAgent(Exe) : DesktopEntry(Exe, " --hidden"));
    }

    // freedesktop.org Desktop Entry: in Exec, a quoted path escapes " ` $ and \, then \ doubles again as in any value, and % is doubled
    internal static string DesktopEntry(string exe, string args)
    {
        var quoted = string.Concat(exe.Select(c => c is '"' or '`' or '$' or '\\' ? "\\" + c : c == '%' ? "%%" : c.ToString()));
        return "[Desktop Entry]\nType=Application\nName=CAMRA\nComment=Les modèles d'IA Camra\n" +
            $"Exec=\"{quoted.Replace("\\", "\\\\")}\"{args}\nIcon={Path.Combine(Path.GetDirectoryName(exe)!, "icon.png").Replace("\\", "\\\\")}\n" +
            "Terminal=false\nCategories=Development;Utility;\nStartupWMClass=CamraClient\n";
    }

    internal static string LaunchAgent(string exe) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
        "<plist version=\"1.0\"><dict><key>Label</key><string>fr.camra.client</string><key>RunAtLoad</key><true/>" +
        $"<key>ProgramArguments</key><array><string>{System.Security.SecurityElement.Escape(exe)}</string><string>--hidden</string></array></dict></plist>\n";
}
