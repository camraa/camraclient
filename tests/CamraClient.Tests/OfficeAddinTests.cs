using Xunit;

namespace CamraClient.Tests;

public class OfficeAddinTests
{
    static string Manifest(string id = OfficeAddin.Id, string page = "https://camra.fr/office.html", string icon = "https://camra.fr/assets/office/icon-32.png") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <OfficeApp xmlns="http://schemas.microsoft.com/office/appforoffice/1.1" xmlns:bt="http://schemas.microsoft.com/office/officeappbasictypes/1.0">
          <Id>{id}</Id>
          <DefaultSettings><SourceLocation DefaultValue="{page}"/></DefaultSettings>
          <bt:Image id="Icon" DefaultValue="{icon}"/>
        </OfficeApp>
        """;

    [Fact]
    public void Our_manifest_is_accepted() => Assert.True(OfficeAddin.IsOurs(Manifest()));

    [Fact]
    public void Anything_else_is_refused()
    {
        Assert.False(OfficeAddin.IsOurs("<html>404</html>"));
        Assert.False(OfficeAddin.IsOurs("not xml"));
        Assert.False(OfficeAddin.IsOurs(Manifest(id: "00000000-0000-0000-0000-000000000000")));
        Assert.False(OfficeAddin.IsOurs(Manifest(page: "https://camra.fr.pirate.example/office.html")));
        Assert.False(OfficeAddin.IsOurs(Manifest(page: "http://camra.fr/office.html")));
        Assert.False(OfficeAddin.IsOurs(Manifest(icon: "https://pirate.example/icon.png")));
    }
}
