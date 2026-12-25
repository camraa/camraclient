using System.Drawing;
using System.Globalization;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>First launch (wwwroot/first-run.js) and colour of the windows (wwwroot/themes.js).</summary>
public static class Welcome
{
    /// <summary>An empty folder for a customer who has no project yet: "Camra/Premier essai" in the documents. The one already there is used again.</summary>
    public static JsonObject TrialFolder(string? documents = null)
    {
        documents ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (documents == "") documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dir = Path.Combine(documents, "Camra", L.T("Premier essai"));
        Directory.CreateDirectory(dir);
        return Look(dir);
    }

    /// <summary>Is there something to explain in this folder? Decides what the guide proposes.</summary>
    public static JsonObject Look(string dir)
    {
        var empty = true;
        try { empty = !Directory.EnumerateFileSystemEntries(dir).Any(); } catch { } // no right to read it: nothing to explain either
        return new JsonObject { ["path"] = dir, ["empty"] = empty };
    }

    public const string DefaultColor = "#0b0a10";

    /// <summary>"#rrggbb" written by the page; anything else is the colour of the default theme.</summary>
    public static Color ColorOf(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n)
            ? Color.FromArgb(n >> 16 & 255, n >> 8 & 255, n & 255) : ColorOf(DefaultColor);

    public static bool IsDark(Color c) => (c.R * 299 + c.G * 587 + c.B * 114) / 1000 < 128;
}
