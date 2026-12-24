using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class SigmaTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "camra-sigma-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static string Wrap(string detection) => "title: t\nlogsource:\n  category: test\ndetection:\n" + string.Join("\n", detection.Split('\n').Select(l => "  " + l));
    static bool Hit(string detection, params (string, string)[] fields)
    {
        var e = new Sigma.Event("");
        foreach (var (k, v) in fields) e.Add(k, v);
        return Sigma.Parse(Wrap(detection)).Single().Matches(e);
    }
    static bool Sel(string line, string value) => Hit("s:\n  " + line + "\ncondition: s", ("F", value));

    [Theory]
    [InlineData("F: abc", "ABC", true)]
    [InlineData("F: abc", "abcd", false)]
    [InlineData("F: a*c?", "axxcz", true)]
    [InlineData("F: a*c?", "axxc", false)]
    [InlineData(@"F: 'a\*c'", "a*c", true)]
    [InlineData(@"F: 'a\*c'", "abc", false)]
    [InlineData(@"F: 'C:\\*'", @"C:\x", true)]
    [InlineData(@"F|contains: '\Temp\'", @"C:\Temp\a.exe", true)]          // the final \ must not escape anything
    [InlineData(@"F|startswith: 'C:\Temp\'", @"c:\temp\a", true)]
    [InlineData(@"F|endswith: '\cmd.exe'", @"C:\Windows\CMD.exe", true)]
    [InlineData(@"F|endswith: '\cmd.exe'", @"C:\Windows\cmd.exe.bak", false)]
    [InlineData("F|contains: [x, y]", "ay", true)]
    [InlineData("F|contains|all: [x, y]", "ay", false)]
    [InlineData("F|contains|all: [x, y]", "yx", true)]
    [InlineData("F|contains|cased: Ab", "xab", false)]
    [InlineData("F|re: '^a.c$'", "abc", true)]
    [InlineData("F|re: '^a.c$'", "ABC", false)]
    [InlineData("F|re|i: '^a.c$'", "ABC", true)]
    [InlineData("F|re: 'a(?!b)'", "ab", false)]                             // lookahead: the other engine
    [InlineData("F|cidr: 10.0.0.0/8", "10.2.3.4", true)]
    [InlineData("F|cidr: 10.0.0.0/8", "11.2.3.4", false)]
    [InlineData("F|gte: 10", "10", true)]
    [InlineData("F|lt: 10", "9", true)]
    [InlineData("F|lt: 10", "x", false)]
    [InlineData("F|exists: true", "", true)]
    [InlineData("F|exists: false", "", false)]
    [InlineData("F: null", "", true)]
    [InlineData("F: null", "a", false)]
    [InlineData("F: 'null'", "null", true)]
    [InlineData("F: 4688", "4688", true)]
    [InlineData("F|neq: a", "b", true)]
    [InlineData("F|windash|contains: ' -enc '", "powershell /enc x", true)]
    [InlineData("F|base64: foo", "Zm9v", true)]
    public void Values(string line, string value, bool expected) => Assert.Equal(expected, Sel(line, value));

    [Fact]
    public void Base64_finds_the_text_at_every_offset()
    {
        foreach (var pre in new[] { "", "a", "ab", "abc" })
            foreach (var post in new[] { "", "z", "zz" })
            {
                Assert.True(Sel("F|base64offset|contains: 'http://'", Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(pre + "http://" + post))), pre + "|" + post);
                Assert.True(Sel("F|wide|base64offset|contains: 'IEX'", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(pre + "IEX" + post))), pre + "|" + post);
            }
        Assert.False(Sel("F|base64offset|contains: 'http://'", Convert.ToBase64String("ftp://aaaa"u8)));
    }

    [Theory]
    [InlineData("a and not b", true)]
    [InlineData("a and b", false)]
    [InlineData("b or a and not (b or c)", true)]
    [InlineData("not a or b", false)]
    [InlineData("1 of sel*", true)]
    [InlineData("all of sel*", false)]
    [InlineData("2 of them", true)]           // a, sel1
    [InlineData("3 of them", false)]
    public void Conditions(string condition, bool expected) =>
        Assert.Equal(expected, Hit("a:\n  F: 1\nb:\n  F: 2\nc:\n  F: 3\nsel1:\n  F: 1\nsel2:\n  F: 2\n_x:\n  F: 1\ncondition: " + condition, ("F", "1")));

    [Fact]
    public void Keywords_and_lists_of_maps()
    {
        Assert.True(Hit("k:\n  - mimikatz\n  - other\ncondition: k", ("Any", "run MIMIKATZ now")));
        Assert.True(Hit("s:\n  - A: 1\n    B: 1\n  - C: 3\ncondition: s", ("C", "3")));
        Assert.False(Hit("s:\n  - A: 1\n    B: 1\n  - C: 3\ncondition: s", ("A", "1")));
        Assert.True(Hit("s:\n  A|fieldref: B\ncondition: s", ("A", "x"), ("B", "X")));
    }

    [Theory]
    [InlineData("s:\n  F: 1\ncondition: s | count() > 5", "count()")]
    [InlineData("s:\n  F: 1\ncondition: t", "« t »")]
    [InlineData("s:\n  F: 1\ncondition: s and", "incomplète")]
    [InlineData("s:\n  F: 1\ncondition: (s", "parenthèse")]
    [InlineData("s:\n  F|nope: 1\ncondition: s", "nope")]
    [InlineData("s:\n  F|re: '('\ncondition: s", "régulière")]
    [InlineData("s:\n  F: 1", "condition")]
    [InlineData("s: [", "YAML")]
    public void Mistakes_are_explained(string detection, string says) => Assert.Contains(says, Assert.Throws<Sigma.RuleError>(() => Sigma.Parse(Wrap(detection))).Message);

    [Fact]
    public void Deep_yaml_does_not_crash_the_app() => Assert.Throws<Sigma.RuleError>(() => Sigma.Parse(new string('[', 100_000)));

    const string Rule = """
        title: Encoded PowerShell
        logsource:
          product: windows
          category: process_creation
        detection:
          sel:
            Image|endswith: '\powershell.exe'
            CommandLine|contains: ' -enc '
          condition: sel
        """;

    JsonNode Run(string name, string content)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        var f = Rules.Add([p])[0]!;
        return Rules.TestSigma(Rule, [(int)f["id"]!])["files"]![0]!;
    }
    static void Two(JsonNode r, int events = 3) { Assert.Null(r["error"]); Assert.Equal((events, 1), ((int)r["events"]!, (int)r["matches"]!)); }

    const string A = @"C:\\Windows\\powershell.exe", B = "powershell -enc AAAA";

    [Fact]
    public void Logs_in_every_format()
    {
        var hit = $"{{\"EventID\":1,\"Image\":\"{A}\",\"CommandLine\":\"{B}\"}}";
        var otherEvent = $"{{\"EventID\":3,\"Image\":\"{A}\",\"CommandLine\":\"{B}\"}}";       // same text, but a network event
        var miss = "{\"EventID\":1,\"Image\":\"C:\\\\a.exe\",\"CommandLine\":\"a\"}";
        Two(Run("a.jsonl", hit + "\n\n" + otherEvent + "\n" + miss));
        Two(Run("a.json", "[" + hit + ",\n" + otherEvent + "," + miss + "]"));
        Two(Run("nested.json", $"{{\n\"winlog\":{{\"event_id\":1,\"event_data\":{{\"Image\":\"{A}\",\"CommandLine\":\"{B}\"}}}}\n}}"), 1);
        Two(Run("a.csv", "EventID;Image;CommandLine\n1;C:\\Windows\\powershell.exe;\"powershell -enc \"\"A;\nB\"\"\"\n3;C:\\Windows\\powershell.exe;powershell -enc A\n1;x;y"));
        string Ev(int id, string image, string cmd, string names = "Image CommandLine") => $"<Event xmlns=\"http://schemas.microsoft.com/win/2004/08/events/event\"><System><Provider Name=\"P\"/><EventID>{id}</EventID><Channel>{(id == 4688 ? "Security" : "Microsoft-Windows-Sysmon/Operational")}</Channel></System><EventData><Data Name=\"{names.Split(' ')[0]}\">{image}</Data><Data Name=\"{names.Split(' ')[1]}\">{cmd}</Data></EventData></Event>";
        Two(Run("a.xml", "<?xml version=\"1.0\"?><Events>" + Ev(4688, @"C:\powershell.exe", B, "NewProcessName ProcessCommandLine") + Ev(3, @"C:\powershell.exe", B) + Ev(1, "x", "y") + "</Events>"));
    }

    [Fact]
    public void Bad_logs_are_reported()
    {
        Assert.Contains("ligne 2", (string)Run("b.jsonl", "{\"a\":1}\n{oops")["error"]!);
        Assert.NotNull(Run("b.xml", "<!DOCTYPE x [<!ENTITY a \"b\">]><Events><Event>&a;</Event></Events>")["error"]);
        Assert.Equal(1, (int)Run("plain.log", "just a line")["unknown"]!);
    }

#if WINDOWS
    [Fact]
    public void Reads_a_real_evtx()
    {
        var p = Path.Combine(_dir, "a.evtx");
        using (var x = System.Diagnostics.Process.Start("wevtutil", ["epl", "System", p, "/q:*[System[(EventRecordID<50000)]]"])) x!.WaitForExit(60000);
        var e = Logs.Read(p).Take(5).ToList();
        Assert.NotEmpty(e);
        Assert.All(e, x => Assert.Equal("System", x.First("Channel")));
        Assert.All(e, x => Assert.True(int.TryParse(x.First("EventID"), out _)));
    }
#endif
}
