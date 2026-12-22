using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

// The agent must not change the encoding of the files it edits (audit of 2026-12-22, point 5)
public class TextFileTests
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "enc-" + Guid.NewGuid().ToString("N")[..6])).FullName;

    Task<string> Run(string tool, JsonObject args) => Tools.Execute(tool, args, new Session { Cwd = _dir }, CancellationToken.None);
    Task<string> Edit(string path, string from, string to) => Run("edit_file", new JsonObject { ["path"] = path, ["old_string"] = from, ["new_string"] = to });

    string Write(string name, byte[] bytes)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    [Fact]
    public async Task Editing_an_old_windows_file_keeps_every_other_byte()
    {
        // "// é à ç" in the PC's old code page (single bytes, not valid UTF-8)
        byte[] head = [0x2F, 0x2F, 0x20, 0xE9, 0x20, 0xE0, 0x20, 0xE7, 0x0D, 0x0A];
        var p = Write("old.cpp", [.. head, .. "int x = 1;\r\n"u8]);
        Assert.StartsWith("Modifié", await Edit(p, "x = 1", "x = 2"));
        Assert.Equal((byte[])[.. head, .. "int x = 2;\r\n"u8], File.ReadAllBytes(p));
    }

    [Fact]
    public async Task Byte_order_marks_and_utf16_are_kept()
    {
        foreach (var enc in new Encoding[] { new UTF8Encoding(true), new UTF8Encoding(false), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            byte[] File1(string t) => [.. enc.GetPreamble(), .. enc.GetBytes(t)];
            var p = Write("f.txt", File1("été 1\r\n漢字"));
            Assert.StartsWith("Modifié", await Edit(p, "été 1", "hiver 2 ❄"));
            Assert.Equal(File1("hiver 2 ❄\r\n漢字"), File.ReadAllBytes(p));
            Assert.Contains("1\thiver 2 ❄", await Run("read_file", new JsonObject { ["path"] = p }));
        }
    }

    [Fact]
    public async Task A_character_the_encoding_does_not_have_changes_nothing()
    {
        byte[] bytes = [0xE9, 0xE0, 0x20, 0x61];
        var p = Write("old.txt", bytes);
        Assert.StartsWith("Erreur", await Edit(p, "a", "🚀"));
        Assert.Equal(bytes, File.ReadAllBytes(p));
        // a whole new content is still written, in UTF-8
        await Run("write_file", new JsonObject { ["path"] = p, ["content"] = "🚀 é" });
        Assert.Equal("🚀 é", File.ReadAllText(p));
    }

    [Fact]
    public async Task Rewriting_a_file_keeps_its_byte_order_mark_and_a_new_file_has_none()
    {
        var p = Write("bom.ps1", [0xEF, 0xBB, 0xBF, 0x61]);
        await Run("write_file", new JsonObject { ["path"] = p, ["content"] = "é" });
        Assert.Equal((byte[])[0xEF, 0xBB, 0xBF, 0xC3, 0xA9], File.ReadAllBytes(p));
        var n = Path.Combine(_dir, "new.txt");
        await Run("write_file", new JsonObject { ["path"] = n, ["content"] = "é" });
        Assert.Equal((byte[])[0xC3, 0xA9], File.ReadAllBytes(n));
    }
}
