namespace CamraClient.Tests;

[Collection("settings")]
public class CrashTests
{
    [Fact]
    public void Scrub_masks_keys_emails_paths_and_the_user_name()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var raw = $"at Foo() in {profile}\\Desktop\\proj\\x.cs:line 3\n" +
                  "key sk-camra-0123456789abcdef and Authorization: Bearer abcdef0123456789xyz\n" +
                  "mail jean.dupont@example.com url https://x.test/?token=s3cr3t&a=1\n" +
                  "D:\\Users\\someone\\file.txt";
        var s = Crash.Scrub(raw);
        Assert.DoesNotContain(profile, s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("proj", s);
        Assert.DoesNotContain("0123456789abcdef", s);
        Assert.Contains("sk-***", s);
        Assert.Contains("Bearer ***", s);
        Assert.DoesNotContain("jean.dupont", s);
        Assert.DoesNotContain("s3cr3t", s);
        Assert.DoesNotContain("someone", s);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, s, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Could not find file 'C:\\Clients\\Jean Dupont\\contrat 2.pdf'.", "Could not find file '<path>'.")]
    [InlineData("Fichier introuvable : « D:\\Projets\\Secret X\\a.txt » ici", "Fichier introuvable : « <path> » ici")]
    [InlineData("open \\\\serveur\\partage\\a.txt failed", "open <path> failed")]
    [InlineData("no such file /home/lea/projet/a.c", "no such file <path>")]
    [InlineData("denied (/mnt/disque/x)", "denied (<path>")]
    [InlineData("GET https://intranet.client.fr/mcp?x=1 failed", "GET <url> failed")]
    [InlineData("see file:///C:/Clients/a.txt now", "see <url> now")]
    [InlineData("refused (192.168.1.20:3000)", "refused (<ip>)")]
    [InlineData("   at CamraClient.Agent.Run() in D:\\a\\camraclient\\src\\Agent.cs:line 12", "   at CamraClient.Agent.Run() in Agent.cs:line 12")]
    // what helps to understand the error stays
    [InlineData("https://camra.fr/api/x 502 and https://app.camra.local/app.js:12:3", "https://camra.fr/api/x 502 and https://app.camra.local/app.js:12:3")]
    [InlineData("System.Runtime, Version=11.0.0.0, 3/4 and/or a: b", "System.Runtime, Version=11.0.0.0, 3/4 and/or a: b")]
    public void Scrub_keeps_the_error_and_masks_where_it_happened(string raw, string expected) => Assert.Equal(expected, Crash.Scrub(raw));

    [Fact]
    public async Task Reports_are_sent_without_the_key()
    {
        using var site = FreePort.Listen(out var port);
        var (url, key) = (Environment.GetEnvironmentVariable("CAMRA_SITE_URL"), Environment.GetEnvironmentVariable("CAMRA_API_KEY"));
        Environment.SetEnvironmentVariable("CAMRA_SITE_URL", $"http://127.0.0.1:{port}");
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "sk-camra-0123456789abcdef");
        try
        {
            Crash.Discard();
            Crash.Capture(new InvalidOperationException("boom"), "ui");
            var sending = Crash.Send(CancellationToken.None);
            var c = await site.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var auth = c.Request.Headers["Authorization"];
            var body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
            c.Response.Close();
            Assert.Null(auth);
            Assert.Contains("boom", body);
            Assert.Equal(1, await sending);
            Assert.Equal(0, Crash.Pending()["count"]!.GetValue<int>());
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_SITE_URL", url); Environment.SetEnvironmentVariable("CAMRA_API_KEY", key); }
    }

    [Fact]
    public void An_app_that_stopped_without_closing_is_reported_at_the_next_start()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var file = Path.Combine(dir, "running.json");
        int Reported() { var n = Crash.Pending()["count"]!.GetValue<int>(); Crash.Discard(); return n; }
        Crash.Discard();
        LastRun.Start(dir);
        LastRun.End();
        LastRun.Start(dir);
        Assert.Equal(0, Reported());                                   // closed normally

        File.WriteAllText(file, $"{{\"version\":\"0.1.2\",\"at\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}");
        LastRun.Start(dir);
        var r = Crash.Pending()["items"]![0]!;
        Assert.Equal("abrupt", r["kind"]!.ToString());
        Assert.Equal("0.1.2", r["version"]!.ToString());                // the version that crashed, not the one that starts
        Assert.Equal(1, Reported());

        File.WriteAllText(file, "{\"version\":\"0.1.2\",\"at\":1}");
        LastRun.Start(dir);
        Assert.Equal(0, Reported());                                   // the PC was restarted since

        File.WriteAllText(file, "{");
        LastRun.Start(dir);
        Assert.Equal(0, Reported());
        LastRun.End();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void The_journal_masks_the_details_and_stays_small()
    {
        Journal.Add("essai", "clé sk-camra-0123456789abcdef\ndans 'C:\\Clients\\a.txt'");
        var line = Journal.Tail().TrimEnd().Split('\n')[^1];
        Assert.EndsWith("essai : clé sk-*** dans '<path>'", line);
        for (var i = 0; i < 1500; i++) Journal.Add("ligne " + i, new string('x', 400));
        Assert.True(Directory.GetFiles(TestSetup.DataDir, "journal.log*").Sum(f => new FileInfo(f).Length) < 2 * Journal.MaxBytes + 2000);
        var tail = Journal.Tail(1000);
        Assert.True(tail.Length <= 1000);
        Assert.Matches(@"^\d{4}-\d\d-\d\d ", tail);
        Assert.Contains("ligne 1499", tail);
    }

    [Fact]
    public void Reports_wait_on_disk_until_sent_or_discarded()
    {
        Crash.Discard();
        Crash.Capture(new InvalidOperationException("boom sk-abcdefghijkl"), "ui");
        var p = Crash.Pending();
        Assert.Equal(1, p["count"]!.GetValue<int>());
        Assert.Equal("ask", p["mode"]!.ToString());
        Assert.DoesNotContain("abcdefghijkl", p.ToJsonString());
        Crash.Discard();
        Assert.Equal(0, Crash.Pending()["count"]!.GetValue<int>());
    }
}
