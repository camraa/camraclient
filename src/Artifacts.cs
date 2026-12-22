namespace CamraClient;

/// <summary>Artifacts (wwwroot/artifacts.js): what their frame may load, and the names of the files saved from them.</summary>
internal static class Artifacts
{
    /// <summary>Only the empty page the artifact is written in (and its #anchors), never another address.</summary>
    public static bool MayLoad(string uri, string origin) =>
        uri.Split('#')[0].Equals(origin + "artifact.html", StringComparison.OrdinalIgnoreCase);

    /// <summary>File name proposed in the save dialog: always .html or .svg, whatever the page asks.</summary>
    public static string FileName(string? name)
    {
        var ext = Path.GetExtension(name ?? "").Equals(".svg", StringComparison.OrdinalIgnoreCase) ? ".svg" : ".html";
        var stem = string.Concat(Path.GetFileNameWithoutExtension(name ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-');
        return (stem == "" ? "artifact" : stem[..Math.Min(stem.Length, 80)]) + ext;
    }
}
