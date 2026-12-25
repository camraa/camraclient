#if WINDOWS
using Microsoft.Win32;
#endif
using System.Xml.Linq;

namespace CamraClient;

/// <summary>
/// The CAMRA pane of Word, Excel and PowerPoint (camra.fr/office.html). Office reads the add-ins of this user from the registry:
/// one value per add-in, its name = the id of the add-in, its data = the path of the manifest on this PC. No admin rights needed.
/// </summary>
public static class OfficeAddin
{
    public const string Id = "7f6c2b1e-3d0a-4c58-9a47-5e1f8b2d6c93";
    public const string ManifestUrl = "https://camra.fr/download/camra-office.xml";
    const int MaxManifest = 200_000;

    /// <summary>Only our own add-in, with every address on camra.fr: anything else is refused before Office sees it.</summary>
    public static bool IsOurs(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); } catch { return false; }
        if (doc.DocumentType != null || doc.Root is not { } root || root.Name.LocalName != "OfficeApp") return false;
        if (!string.Equals(root.Elements().FirstOrDefault(e => e.Name.LocalName == "Id")?.Value.Trim(), Id, StringComparison.OrdinalIgnoreCase)) return false;
        var pages = root.Descendants().Where(e => e.Name.LocalName == "SourceLocation").Select(e => (string?)e.Attribute("DefaultValue")).OfType<string>().ToList();
        var urls = root.Descendants().Where(e => e.Name.LocalName is "Url" or "Image").Select(e => (string?)e.Attribute("DefaultValue")).OfType<string>();
        return pages.Count > 0 && pages.Concat(urls).All(u => Uri.TryCreate(u, UriKind.Absolute, out var a) && a.Scheme == "https" && a.Host == "camra.fr" && a.IsDefaultPort);
    }

#if WINDOWS
    const string Key = @"Software\Microsoft\Office\16.0\Wef\Developer";
    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxManifest };
    static string Manifest => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamraClient", "office", "camra-office.xml");

    public static bool Installed
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Id) is string p && File.Exists(p); }
    }

    public static async Task Install()
    {
        string xml;
        try { xml = await Http.GetStringAsync(ManifestUrl); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new Exception("Impossible de télécharger le module Office depuis camra.fr."); }
        if (!IsOurs(xml)) throw new Exception("Le module Office reçu n'est pas celui de CAMRA : rien n'a été installé.");
        Directory.CreateDirectory(Path.GetDirectoryName(Manifest)!);
        await File.WriteAllTextAsync(Manifest, xml);
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        k.SetValue(Id, Manifest);
    }

    public static void Remove()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Key, true)) k?.DeleteValue(Id, false);
        try { File.Delete(Manifest); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the registry value is what counts
    }
#endif
}
