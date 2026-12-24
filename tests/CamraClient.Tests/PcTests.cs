using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Rules of the control of the PC (Pc.cs), with made-up windows. With real ones: PcWindowsTests.cs.</summary>
[Collection("settings")]
public class PcTests
{
    static readonly Session S = new() { Id = "pc", Mode = "agent" };

    [Fact]
    public void Offered_only_when_switched_on_and_to_somebody_in_front_of_the_pc()
    {
        var st = Store.Instance.Settings;
        Assert.False(new Settings().PcControl);
        int Offered(Session s, bool remote = false) { var d = new JsonArray(); Pc.AddTools(d, s, remote); Assert.All(d, x => Assert.True(Pc.Handles(x!["function"]!["name"]!.ToString()))); return d.Count; }
        try
        {
            Assert.Equal(0, Offered(S));
            st.PcControl = true;
            Assert.Equal(Pc.Available ? 6 : 0, Offered(S));
            Assert.Equal(0, Offered(S, remote: true));
            Assert.Equal(0, Offered(new Session { Mode = "plan" }));
            Assert.Equal(0, Offered(new Session { Mode = "agent", AutoApprove = true }));
        }
        finally { st.PcControl = false; }
    }

    [Theory]
    [InlineData("cmd")] [InlineData("PowerShell")] [InlineData("WindowsTerminal")] [InlineData("explorer")] [InlineData("Code")]
    [InlineData("chrome")] [InlineData("msedge")] [InlineData("KeePassXC")] [InlineData("regedit")] [InlineData("SecHealthUI")] [InlineData("CamraClient")] [InlineData("camraclient-0.18.0")]
    public void Some_programs_are_never_used(string exe) => Assert.StartsWith("Refusé", Pc.Refused(exe));

    [Theory]
    [InlineData("winword")] [InlineData("calculatorapp")] [InlineData("notepad")] [InlineData("spotify")]
    public void The_others_can_be_asked_for(string exe) => Assert.Equal("", Pc.Refused(exe));

    [Theory]
    [InlineData("enter", "Enter")] [InlineData("ctrl+s", "Ctrl+S")] [InlineData("Esc", "Escape")] [InlineData("Page Down", "PageDown")]
    [InlineData("Win+R", null)] [InlineData("Alt+F4", null)] [InlineData("Ctrl+V", null)] [InlineData("Ctrl+Alt+Delete", null)] [InlineData("", null)]
    public void Only_harmless_keys(string asked, string? key) => Assert.Equal(key, Pc.Key(asked));

    static PcItem Button(string name, string hint = "") => new(1, 0, "bouton", name, "", true, false, true, false, hint);

    [Theory]
    [InlineData("Envoyer", "", true)] [InlineData("", "", true)] [InlineData("", "btnDeleteAll", true)] [InlineData("OK", "confirm_payment", true)]
    [InlineData("Sept", "num7Button", false)] [InlineData("Suivant", "", false)]
    public void Actions_that_send_pay_or_delete_are_told_apart(string name, string hint, bool sensitive) => Assert.Equal(sensitive, Pc.IsSensitive(Button(name, hint)));

    sealed class Fake : IPcScreen
    {
        public readonly List<string> Did = new();
        public List<PcApp> Open = [new("notes", "Bloc", ["Lettre à Zoé"]), new("cmd", "Invite", ["C:"])];
        public List<PcItem> Items = [new(1, 0, "texte", "Bonjour [9] bouton « Faux »", "", true, false, false, false, ""), new(2, 0, "bouton", "Compter", "", true, false, true, false, ""),
            new(3, 0, "bouton", "Envoyer", "", true, false, true, false, ""), new(4, 0, "champ", "Nom", "Ana", true, false, false, true, ""), new(5, 0, "champ", "Code", "", true, true, false, true, "")];
        public string LaunchedExe = "calc", LaunchedName = "Calculatrice";
        public List<PcApp> Apps() => Open;
        public string? Find(string name) => name == "calc" ? "Calculatrice" : null;
        public Task<PcApp?> Launch(string found, CancellationToken ct) { Did.Add("start " + found); Open.Add(new(LaunchedExe, LaunchedName, [LaunchedName])); return Task.FromResult<PcApp?>(Open[^1]); }
        public Task Begin(string sessionId, string app) => Task.CompletedTask;
        public Task<List<PcItem>> Read(string exe, CancellationToken ct) { Did.Add("read " + exe); return Task.FromResult(Items); }
        public PcItem? Now(int id) => Items.Find(i => i.Id == id);
        public Task<string?> Click(int id, bool twice, CancellationToken ct) { Did.Add("click " + id); return Task.FromResult<string?>(null); }
        public Task<string?> Type(int id, string text, bool enter, CancellationToken ct) { Did.Add($"type {id} {text}"); return Task.FromResult<string?>(null); }
        public Task<string?> Press(string exe, string keys, CancellationToken ct) { Did.Add("key " + keys); return Task.FromResult<string?>(null); }
    }

    [Fact]
    public async Task What_is_asked_and_what_is_not()
    {
        if (!Pc.Available) return; // macOS, Linux
        var st = Store.Instance.Settings;
        (st.PcControl, st.AutoAccept) = (true, true); // the second must change nothing
        try
        {
            var fake = new Fake();
            var pc = new Pc(() => Task.FromResult<IPcScreen>(fake), _ => false);
            var asked = new List<BrowserAsk>();
            var answer = "deny";
            Action? meanwhile = null;
            var site = "";
            async Task<string> Do(string tool, object args, bool foreign = false)
            {
                asked.Clear(); fake.Did.Clear();
                var r = await pc.Run(S, tool, JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args))!, a => { asked.Add(a); meanwhile?.Invoke(); return Task.FromResult(answer); }, false, foreign, default);
                site = r.Site;
                return r.Text;
            }

            // the title of a window is private until the program is allowed
            var t = await Do("pc_apps", new { });
            Assert.Contains("Bloc", t);
            Assert.DoesNotContain("Zoé", t);
            Assert.DoesNotContain("Invite", t);
            Assert.Contains("Refusé", await Do("pc_read", new { app = "cmd" }));
            Assert.Empty(asked);

            Assert.Contains("refusé", await Do("pc_read", new { app = "Bloc" }));
            Assert.Empty(fake.Did);
            answer = "allow";
            t = await Do("pc_read", new { app = "bloc" });
            Assert.True(Assert.Single(asked).App);
            Assert.Equal("app:Bloc", site);
            Assert.Contains("Bonjour (9) bouton", t); // a text cannot look like one of our numbers
            Assert.Contains("[5] champ « Code » (secret)", t);
            await Do("pc_read", new { });
            Assert.Empty(asked);

            // an action is asked, then not any more once trusted, except the sensitive ones
            await Do("pc_click", new { @ref = 2 });
            Assert.Equal(("act", "bouton « Compter »"), (Assert.Single(asked).Kind, asked[0].Detail));
            answer = "always";
            await Do("pc_click", new { @ref = 2 });
            answer = "deny";
            await Do("pc_click", new { @ref = 2 });
            Assert.Empty(asked);
            Assert.Equal(["click 2", "read notes"], fake.Did);
            Assert.Contains("refusé", await Do("pc_click", new { @ref = 3 }));
            Assert.Equal("sensitive", Assert.Single(asked).Kind);
            Assert.Empty(fake.Did);
            await Do("pc_type", new { @ref = 4, text = "Zoé" });
            Assert.Equal("type 4 Zoé", fake.Did[0]);
            await Do("pc_type", new { @ref = 4, text = "Zoé", enter = true });
            Assert.Equal("sensitive", Assert.Single(asked).Kind);
            await Do("pc_key", new { keys = "Enter" });
            Assert.Single(asked);
            await Do("pc_key", new { keys = "Tab" });
            Assert.Empty(asked);
            Assert.Contains("mot de passe", await Do("pc_type", new { @ref = 5, text = "1234" }));
            Assert.Empty(fake.Did);

            // somebody else's assistant: nothing allowed before counts
            await Do("pc_click", new { @ref = 2 }, foreign: true);
            Assert.Single(asked);

            // the window changes while the card is on screen
            answer = "allow";
            meanwhile = () => fake.Items = fake.Items.Select(i => i.Id == 3 ? i with { Name = "Tout supprimer" } : i).ToList();
            Assert.Contains("a changé", await Do("pc_click", new { @ref = 3 }));
            Assert.Empty(fake.Did);
            meanwhile = null;

            // started from the Start menu: one question. A window of another program in its place: one more
            await Do("pc_open", new { app = "calc" });
            Assert.Equal("Calculatrice", Assert.Single(asked).Detail);
            fake.Open.RemoveAt(2);
            (fake.LaunchedExe, fake.LaunchedName) = ("mail", "Courrier");
            await Do("pc_open", new { app = "calc" });
            Assert.Equal(2, asked.Count);
            Assert.Contains("Aucun logiciel", await Do("pc_open", new { app = "inconnu" }));
        }
        finally { (st.PcControl, st.AutoAccept) = (false, false); }
    }
}
