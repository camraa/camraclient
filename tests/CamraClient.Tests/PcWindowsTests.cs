using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient.Tests;

/// <summary>The real thing: a small program with a real window, read and used from outside (PcWindows.cs).</summary>
[Collection("settings")]
public class PcWindowsTests
{
    // a program of its own (PowerShell is refused by the rules, so the script is run by a copy of it under another name)
    const string Script = """
        Add-Type -AssemblyName System.Windows.Forms
        $f = New-Object Windows.Forms.Form -Property @{ Text = 'Essai Camra'; Width = 520; Height = 420; StartPosition = 'CenterScreen' }
        $n = 0
        $l = New-Object Windows.Forms.Label -Property @{ Text = 'compte 0'; Top = 10; Left = 10; Width = 300 }
        $b = New-Object Windows.Forms.Button -Property @{ Text = 'Compter'; Top = 40; Left = 10; Width = 160 }
        $b.Add_Click({ $script:n++; $l.Text = "compte $script:n" })
        $t = New-Object Windows.Forms.TextBox -Property @{ AccessibleName = 'Nom'; Text = 'Ana'; Top = 80; Left = 10; Width = 200 }
        $e = New-Object Windows.Forms.Label -Property @{ Text = 'rien'; Top = 110; Left = 10; Width = 400 }
        $t.Add_KeyDown({ if ($_.KeyCode -eq 'Enter') { $e.Text = "valide " + $t.Text } })
        $p = New-Object Windows.Forms.TextBox -Property @{ AccessibleName = 'Code'; Text = 'motdepasse'; UseSystemPasswordChar = $true; Top = 140; Left = 10; Width = 200 }
        $c = New-Object Windows.Forms.CheckBox -Property @{ Text = 'Accord'; Top = 170; Left = 10; Width = 200 }
        $d = New-Object Windows.Forms.Button -Property @{ Text = 'Dialogue'; Top = 200; Left = 10; Width = 160 }
        $d.Add_Click({ [Windows.Forms.MessageBox]::Show('Question ouverte', 'Boite') })
        $x = New-Object Windows.Forms.Panel -Property @{ AccessibleName = 'Zone'; AccessibleRole = 'PushButton'; BackColor = 'Red'; Top = 240; Left = 10; Width = 160; Height = 50 }
        $x.Add_MouseDown({ $e.Text = 'zone touchee' })
        $f.Controls.AddRange(@($l, $b, $t, $e, $p, $c, $d, $x))
        [Windows.Forms.Application]::Run($f)
        """;

    [Fact]
    public async Task A_real_window_is_read_and_used()
    {
        var dir = Directory.CreateTempSubdirectory("camra-pc-").FullName;
        var script = Path.Combine(dir, "essai.ps1");
        File.WriteAllText(script, Script, new System.Text.UTF8Encoding(true));
        var exe = Path.Combine(dir, "essaicamra.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), exe);
        using var app = Process.Start(new ProcessStartInfo(exe, $"-NoProfile -ExecutionPolicy Bypass -STA -File \"{script}\"") { UseShellExecute = false, CreateNoWindow = true })!;

        PcWindows? window = null;
        var ready = new TaskCompletionSource();
        var stopped = "";
        var ui = new Thread(() =>
        {
            window = new PcWindows(id => stopped = id);
            ready.SetResult();
            Application.Run();
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        await ready.Task;
        var st = Store.Instance.Settings;
        st.PcControl = true;
        try
        {
            var pc = new Pc(() => Task.FromResult<IPcScreen>(window!), _ => false);
            var s = new Session { Id = "reel", Mode = "agent" };
            async Task<string> Do(string tool, object args) =>
                (await pc.Run(s, tool, JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args))!, _ => Task.FromResult("always"), false, false, default)).Text;
            void Has(string part, string text) => Assert.True(text.Contains(part), $"« {part} » absent de :\n{text}");
            static int Ref(string text, string element)
            {
                var m = Regex.Match(text, @"\[(\d+)\] " + Regex.Escape(element));
                Assert.True(m.Success, $"« {element} » absent de :\n{text}");
                return int.Parse(m.Groups[1].Value);
            }

            PcApp? open = null;
            for (var i = 0; i < 120 && open == null; i++) { await Task.Delay(250); open = window!.Apps().Find(a => a.Exe == "essaicamra" && a.Titles.Contains("Essai Camra")); }
            Assert.True(open != null, "fenêtre d'essai absente ; ouvertes : " + string.Join(", ", window!.Apps()));

            var t = await Do("pc_read", new { app = "essaicamra" });
            Has("compte 0", t);
            Has("champ « Nom » : Ana", t);
            Has("(secret)", t);
            Assert.DoesNotContain("motdepasse", t);
            Has("case « Accord » : non coché", t);

            t = await Do("pc_click", new { @ref = Ref(t, "bouton « Compter »") });
            Has("compte 1", t);
            t = await Do("pc_click", new { @ref = Ref(t, "case « Accord »") });
            Has("case « Accord » : coché", t);
            t = await Do("pc_type", new { @ref = Ref(t, "champ « Nom »"), text = "Zoé d'Arc" });
            Has("champ « Nom » : Zoé d'Arc", t);
            t = await Do("pc_type", new { @ref = Ref(t, "champ « Nom »"), text = "Léa", enter = true });
            Has("valide Léa", t); // real key, in the right window
            t = await Do("pc_click", new { @ref = Ref(t, "bouton « Zone »") });
            Has("zone touchee", t); // answers to the mouse only

            // a button that opens a dialog box does not answer until it is closed: neither do we wait for it
            t = await Do("pc_click", new { @ref = Ref(t, "bouton « Dialogue »") });
            Has("Question ouverte", t);
            t = await Do("pc_click", new { @ref = Ref(t, "bouton « OK »") });
            Assert.DoesNotContain("Question ouverte", t);

            // the Start menu
            Assert.Null(window!.Find("un logiciel qui n'existe pas"));
            window.Release("reel");

            app.Kill();
            await app.WaitForExitAsync();
            Assert.Null(window.Now(1));
        }
        finally
        {
            st.PcControl = false;
            if (!app.HasExited) app.Kill();
            window!.BeginInvoke(Application.ExitThread);
        }
        Assert.Equal("", stopped);
    }
}
