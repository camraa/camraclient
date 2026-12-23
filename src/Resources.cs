using System.Reflection;

namespace CamraClient;

internal static class Resources
{
    static readonly Assembly Asm = typeof(Resources).Assembly;
    static readonly Dictionary<string, string> Names =
        Asm.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    public static Stream? Open(string path) =>
        Names.TryGetValue("wwwroot/" + Uri.UnescapeDataString(path), out var n) ? Asm.GetManifestResourceStream(n) : null;

    // the plugins delivered with the app (../plugins, Plugins.cs): "<id>/<file>"
    const string PluginDir = "camra-plugins/";
    public static IEnumerable<string> Plugins() => Names.Keys.Where(n => n.StartsWith(PluginDir)).Select(n => n[PluginDir.Length..]);
    public static Stream? OpenPlugin(string path) => Names.TryGetValue(PluginDir + path, out var n) ? Asm.GetManifestResourceStream(n) : null;

    public static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        _ => "application/octet-stream"
    };
}
