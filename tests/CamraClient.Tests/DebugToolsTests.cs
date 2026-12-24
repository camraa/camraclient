using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using CamraClient;

namespace CamraClient.Tests;

/// <summary>Crash dumps, debugger commands and driver builds (Dump.cs, CrashCauses.cs, Debugger.cs, DriverKit.cs, DebugTools.cs).</summary>
public class DebugToolsTests
{
    const ulong Nt = 0xFFFFF80010000000, Nv = 0xFFFFF80020000000;

    static void W(byte[] b, int at, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), v);
    static void W(byte[] b, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
    static void Text(byte[] b, int at, string s, uint length) { W(b, at, length); Encoding.Unicode.GetBytes(s).CopyTo(b, at + 4); }

    /// <summary>A small blue screen file laid out like the ones of Windows: header, TRIAGE_DUMP64, drivers, names, stack.</summary>
    static byte[] Kernel(uint code, ulong[] args, ulong[] stack, uint type = 4, int entry = 0xA8, string broken = "")
    {
        var b = new byte[0x8000];
        "PAGEDU64"u8.CopyTo(b);
        W(b, 0xC, 26100u); W(b, 0x30, 0x8664u); W(b, 0x38, code);
        for (var i = 0; i < args.Length; i++) W(b, 0x40 + 8 * i, args[i]);
        W(b, 0x348 + 0xF8, Nt + 0x3000); W(b, 0x348 + 0x98, 0xFFFFA00000001000);
        W(b, 0xF00, 0x45474150u);
        W(b, 0xF98, type);
        W(b, 0xFA8, (ulong)new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc());
        W(b, 0x1030, (ulong)TimeSpan.FromMinutes(125).Ticks);
        const int t = 0x2000, list = 0x3000, pool = 0x4000, st = 0x5000;
        W(b, t + 0x28, (uint)st); W(b, t + 0x2C, (uint)stack.Length * 8);
        W(b, t + 0x30, (uint)list); W(b, t + 0x34, 3u); W(b, t + 0x38, (uint)pool); W(b, t + 0x3C, 0x400u);
        var names = new[] { ("ntoskrnl.exe", Nt), ("nvlddmkm.sys", Nv), ("tcpip.sys", 0xFFFFF80030000000ul) };
        for (var i = 0; i < 3; i++)
        {
            var o = list + i * entry;
            W(b, o, (uint)(pool + i * 0x80));
            W(b, o + 8 + 0x30, names[i].Item2); W(b, o + 8 + 0x40, 0x1000000u);
            Text(b, pool + i * 0x80, names[i].Item1, (uint)names[i].Item1.Length);
        }
        if (broken != "") { W(b, t + 0x40, 0x4200u); Text(b, 0x4200, broken, (uint)broken.Length); }
        for (var i = 0; i < stack.Length; i++) W(b, st + 8 * i, stack[i]);
        return b;
    }

    /// <summary>A program's minidump: system, one thread, modules, exception, stack.</summary>
    static byte[] Program(uint code, ulong fault, ulong[] info, ulong[] stack, bool crash = true)
    {
        var b = new byte[0x4000];
        "MDMP"u8.CopyTo(b);
        W(b, 8, crash ? 4u : 3u); W(b, 12, 32u); W(b, 20, 1_766_000_000u);
        void Dir(int i, uint type, uint size, uint rva) { W(b, 32 + 12 * i, type); W(b, 36 + 12 * i, size); W(b, 40 + 12 * i, rva); }
        Dir(0, 7, 56, 0x100); b[0x100] = 9; W(b, 0x108, 10u); W(b, 0x10C, 0u); W(b, 0x110, 26100u);
        Dir(1, 4, 0, 0x200); W(b, 0x200, 2u);
        (string, ulong)[] mods = [(@"C:\Users\Jean Dupont\jeu\jeu.exe", 0x140000000), (@"C:\Windows\System32\ntdll.dll", 0x7FF800000000)];
        for (var i = 0; i < 2; i++)
        {
            var o = 0x204 + 108 * i;
            W(b, o, mods[i].Item2); W(b, o + 8, 0x200000u); W(b, o + 20, (uint)(0x800 + i * 0x100));
            Text(b, 0x800 + i * 0x100, mods[i].Item1, (uint)mods[i].Item1.Length * 2);
        }
        Dir(2, 3, 0, 0x400); W(b, 0x400, 1u); W(b, 0x404, 42u); W(b, 0x404 + 24, 0x10000ul); W(b, 0x404 + 32, (uint)stack.Length * 8 + 0x40); W(b, 0x404 + 36, 0x2000u); W(b, 0x404 + 40, 1232u); W(b, 0x404 + 44, 0x1000u);
        W(b, 0x1000 + 0xF8, fault); W(b, 0x1000 + 0x98, 0x10040ul); W(b, 0x1000 + 0x78, 0xABCul);
        W(b, 0x2000, 0x140001234ul); // under the stack pointer: an old call, not to be shown
        for (var i = 0; i < stack.Length; i++) W(b, 0x2040 + 8 * i, stack[i]);
        if (crash)
        {
            Dir(3, 6, 168, 0x600); W(b, 0x600, 42u); W(b, 0x608, code); W(b, 0x600 + 24, fault); W(b, 0x600 + 32, (uint)info.Length);
            for (var i = 0; i < info.Length; i++) W(b, 0x600 + 40 + 8 * i, info[i]);
            W(b, 0x600 + 160, 1232u); W(b, 0x600 + 164, 0x1000u);
        }
        return b;
    }

    static Dump Read(byte[] b) => Dump.Read(new MemoryStream(b));

    [Theory]
    [InlineData(0xA8)]
    [InlineData(0x90)]
    [InlineData(0x98)]
    public void A_blue_screen_names_the_driver_whose_code_was_running(int entry)
    {
        var d = Read(Kernel(0xD1, [0x10, 2, 0, Nv + 0x1234], [Nt + 0x5000, 7], entry: entry));
        Assert.Equal("DRIVER_IRQL_NOT_LESS_OR_EQUAL", d.Name);
        Assert.Equal("nvlddmkm.sys", d.Suspect);
        Assert.Equal("NVIDIA", d.Product);
        Assert.Equal("high", d.Confidence);
        Assert.Equal(125, (int)d.Uptime!.Value.TotalMinutes);
        Assert.Equal(["ntoskrnl.exe", "nvlddmkm.sys", "tcpip.sys"], d.Modules.Select(m => m.Name));
        Assert.Contains("nvlddmkm.sys (NVIDIA)", d.Excerpt());
        Assert.DoesNotContain("tcpip.sys", d.Excerpt());
    }

    [Fact]
    public void Without_a_direct_sign_the_stack_is_only_a_lead_and_windows_is_not_blamed()
    {
        var d = Read(Kernel(0x139, [3, 0, 0, 0], [5, Nt + 0x5000, Nv + 0x2000, Nv + 0x2000]));
        Assert.Equal(("nvlddmkm.sys", "medium"), (d.Suspect, d.Confidence));
        Assert.Equal(["ntoskrnl.exe+0x5000", "nvlddmkm.sys+0x2000"], d.Stack.Select(s => s.Where));
        d = Read(Kernel(0x139, [3, 0, 0, 0], [Nt + 0x5000]));
        Assert.Equal(("", "low"), (d.Suspect, d.Confidence));
        Assert.Contains("ne dit pas lequel", d.Cause.ToString());
    }

    [Fact]
    public void The_driver_named_by_windows_comes_first() =>
        Assert.Equal("mondriver.sys", Read(Kernel(0xC4, [0, 0, 0, 0], [Nv + 0x2000], broken: "mondriver.sys")).Suspect);

    [Fact]
    public void A_hardware_error_blames_no_driver_even_one_on_the_stack()
    {
        var d = Read(Kernel(0x124, [0, 0, 0, 0], [Nv + 0x2000]));
        Assert.Equal("", d.Suspect);
        Assert.Contains("matériel", d.Cause.ToString());
    }

    [Fact]
    public void A_full_dump_says_that_its_drivers_are_not_listed()
    {
        var d = Read(Kernel(0x50, [1, 0, 0, 0], [], type: 1));
        Assert.True(d.Partial);
        Assert.Empty(d.Modules);
        Assert.Contains(d.Advice, a => a.Text.Contains("WinDbg"));
    }

    [Fact]
    public void A_program_crash_gives_the_cause_without_the_name_of_the_user()
    {
        var d = Read(Program(0xC0000005, 0x140001000 + 0x500, [1, 8], [0x140003000, 0x7FF800002000]));
        Assert.Equal(("jeu.exe", "jeu.exe", "high"), (d.Process, d.Suspect, d.Confidence));
        Assert.Contains("pointeur vide", d.Cause.ToString());
        Assert.Equal(["jeu.exe+0x3000", "ntdll.dll+0x2000"], d.Stack.Select(s => s.Where));
        Assert.Contains("rax=abc", d.Excerpt());
        Assert.DoesNotContain("Dupont", d.Excerpt() + d.ToJson().ToJsonString());
    }

    [Fact]
    public void A_dump_of_a_running_program_is_not_called_a_crash()
    {
        var d = Read(Program(0, 0x7FF800002000, [], [0x140003000], crash: false));
        Assert.Contains("sans crash", d.Cause.ToString());
        Assert.NotEmpty(d.Registers);
    }

    [Fact]
    public void Damaged_files_are_refused_with_a_sentence()
    {
        Assert.Throws<InvalidDataException>(() => Read([]));
        Assert.Throws<InvalidDataException>(() => Read("MZ not a dump"u8.ToArray()));
        var rnd = new Random(7);
        foreach (var good in new[] { Kernel(0xD1, [1, 2, 3, Nv + 0x1234], [Nt + 0x5000]), Program(0xC0000005, 0x140001500, [0, 0], [0x140003000]) })
            for (var i = 0; i < 3000; i++)
            {
                var b = (byte[])good.Clone();
                for (var k = 0; k < 12; k++) b[rnd.Next(8, rnd.Next(2) == 0 ? 0x700 : b.Length)] = (byte)(rnd.Next(3) == 0 ? 255 : rnd.Next(256));
                if (i % 3 == 0) b = b[..rnd.Next(b.Length)];
                try { Read(b).ToJson(); } catch (InvalidDataException) { }
            }
    }

    // ------------------------------------------------------------------ what leaves the PC

    [Theory]
    [InlineData(@"C:\Users\Jean Dupont\src\a.c(3)", @"C:\Users\…\src\a.c(3)")]
    [InlineData(@"c:/users/jean/x", "c:/users/…/x")]
    [InlineData(@"C:\Users\Public\x", @"C:\Users\Public\x")]
    [InlineData("jean.dupont@example.com on PC-JEAN", "… on …")]
    [InlineData("jeandup, not jeandupont2", "…, not jeandupont2")]
    [InlineData("key sk-camra-0123456789abcdef0123", "key …")]
    public void Names_and_keys_are_taken_out(string text, string shown) => Assert.Equal(shown, Redact.Clean(text, "jeandup", "PC-JEAN"));

    // ------------------------------------------------------------------ debugger

    [Theory]
    [InlineData("r")]
    [InlineData("r rax, rbx")]
    [InlineData("~3r")]
    [InlineData("~")]
    [InlineData("~*k")]
    [InlineData("kn 30")]
    [InlineData("u fffff800`12345678 L20")]
    [InlineData("dq @rsp L10")]
    [InlineData("dps poi(@rsp+8)")]
    [InlineData("!analyze -v")]
    [InlineData("!irp ffffa00012345678")]
    [InlineData("lmv m nvlddmkm")]
    [InlineData("dt nt!_IRP ffffa00012345678")]
    [InlineData(".exr -1")]
    public void Commands_that_read_are_accepted(string c) => Assert.Null(Debugger.Refuse(c));

    [Theory]
    [InlineData("r rax=1")]
    [InlineData("r rax 1")]
    [InlineData("eb rip 90")]
    [InlineData("ed 1000 1")]
    [InlineData("a rip")]
    [InlineData("f rsp L8 0")]
    [InlineData("g")]
    [InlineData("~0g")]
    [InlineData("t")]
    [InlineData("p")]
    [InlineData("bp main")]
    [InlineData("sxe ld")]
    [InlineData(".shell dir")]
    [InlineData("!!dir")]
    [InlineData(".dump /ma x.dmp")]
    [InlineData(".writemem x 0 L8")]
    [InlineData(".load evil")]
    [InlineData("!evil.run")]
    [InlineData("$$>a.txt")]
    [InlineData("r; .shell dir")]
    [InlineData("k \"x\"")]
    [InlineData("!analyze -v -c x")]
    [InlineData("!verifier /flags 1")]
    [InlineData("dd @@(x++)")]
    [InlineData("dd @@c++(x)")]
    [InlineData(".sympath http://x")]
    [InlineData(".kill")]
    [InlineData(".attach 4")]
    [InlineData("q")]
    [InlineData("")]
    public void Commands_that_act_are_refused(string c) => Assert.NotNull(Debugger.Refuse(c));

    [Theory]
    [InlineData("jeu.exe - PID: 4660 - Module: ntdll.dll - Thread: Main Thread 5678 - x64dbg", 4660, 5678)]
    [InlineData("jeu.exe - PID: 1A2C - Module: jeu.exe - Thread: 3F4 - x64dbg [Elevated]", 0x1A2C, 0x3F4)]
    public void The_title_of_x64dbg_gives_the_program_and_the_thread(string title, int pid, int tid)
    {
        var (pids, tids) = Debugger.FromTitle(title);
        Assert.Contains(pid, pids);
        Assert.Contains(tid, tids);
    }

    [Fact]
    public void Threads_are_found_by_their_number_and_private_programs_are_never_read()
    {
        const string list = ".  0  Id: 1a2c.10 Suspend: 1 Teb: 0 Unfrozen\n   1  Id: 1a2c.3f4 Suspend: 1 Teb: 0 Unfrozen \"Main\"\n";
        Assert.Equal(1, Debugger.ThreadIndex(list, 0x3F4));
        Assert.Equal(-1, Debugger.ThreadIndex(list, 0x99));
        foreach (var n in new[] { "lsass", "LSASS.exe", "KeePass.exe", "chrome", "opera_gx.exe" }) Assert.True(Debugger.IsPrivate(n), n);
        Assert.False(Debugger.IsPrivate("jeu.exe"));
    }

    [Fact]
    public void The_output_of_the_debugger_is_cut_by_command()
    {
        var text = "Microsoft (R) Windows Debugger\n0:000> cdb: Reading initial command '.echo #camra0; r; .echo #camra1; k; .echo #camra-end; q'\n#camra0\nrax=1\n#camra1\n*** WARNING: x\nntdll!a+1\n#camra-end\nquit:\n";
        Assert.Equal("> r\nrax=1\n\n> k\nntdll!a+1", Debugger.Sections(text, ["r", "k"]));
        Assert.Contains("ne la contourne pas", Assert.Throws<Exception>(() => Debugger.Sections("Cannot debug pid 12, Win32 error 0n5\n\"Access is denied.\"", ["r"])).Message);
    }

    [Fact]
    public void An_analysis_keeps_the_facts_and_the_names_of_the_stack()
    {
        var f = Debugger.KeyFacts("DRIVER_IRQL_NOT_LESS_OR_EQUAL (d1)\nblah blah\nArg1: 0010, memory\nMODULE_NAME: nvlddmkm\nPROCESS_NAME:  System\nSTACK_TEXT:  \nffff : 0000 1111 : 22 33 : nt!KeBugCheckEx\nffff : 0 : 1 : nvlddmkm+0x12\n\nother");
        Assert.Contains("MODULE_NAME: nvlddmkm", f);
        Assert.Contains("nt!KeBugCheckEx\nnvlddmkm+0x12", f);
        Assert.DoesNotContain("blah", f);
        Assert.DoesNotContain("1111", f);
    }

    // ------------------------------------------------------------------ drivers

    [Fact]
    public void Build_errors_are_listed_once_and_explained()
    {
        const string log = "  Driver.c\r\n" +
            "C:\\src\\drv\\Driver.c(12,5): error C4996: 'ExAllocatePoolWithTag': was declared deprecated [C:\\src\\drv\\drv.vcxproj]\r\n" +
            "C:\\src\\drv\\Driver.c(12,5): error C4996: 'ExAllocatePoolWithTag': was declared deprecated [C:\\src\\drv\\drv.vcxproj]\r\n" +
            "C:\\src\\drv\\Driver.c(30): warning C6011: Dereferencing NULL pointer 'p'.\r\n" +
            "Driver.obj : error LNK2019: unresolved external symbol __imp_VirtualAlloc referenced in function f [C:\\src\\drv\\drv.vcxproj]\r\n" +
            "C:\\VS\\Microsoft.Cpp.targets(456,5): error MSB8040: Spectre-mitigated libraries are required for this project. [C:\\src\\drv\\drv.vcxproj]\r\n" +
            "C:\\src\\drv\\x64\\Debug\\drv.dll : fatal error LNK1120: 1 unresolved externals\r\n";
        var issues = DriverKit.Parse(log, @"C:\src\drv");
        Assert.Equal(["C4996", "C6011", "LNK2019", "MSB8040", "LNK1120"], issues.Select(i => i.Code));
        Assert.Equal(("Driver.c", 12, true), (issues[0].File, issues[0].Line, issues[0].Error));
        Assert.Contains("ExAllocatePool2", issues[0].Hint);
        Assert.Contains("mode utilisateur", issues[2].Hint);
        Assert.Contains("Spectre", issues[3].Hint);
    }

    [Fact]
    public void A_driver_project_is_found_and_its_sources_reviewed()
    {
        var dir = Directory.CreateTempSubdirectory("camra-driver-").FullName;
        File.WriteAllText(Path.Combine(dir, "app.vcxproj"), "<PlatformToolset>v143</PlatformToolset>");
        Assert.Throws<Exception>(() => DriverKit.Pick(dir, ""));
        File.WriteAllText(Path.Combine(dir, "drv.vcxproj"), "<PlatformToolset>WindowsKernelModeDriver10.0</PlatformToolset>");
        Assert.Equal(Path.Combine(dir, "drv.vcxproj"), DriverKit.Pick(dir, ""));
        Assert.Equal(Path.Combine(dir, "drv.vcxproj"), DriverKit.Pick(dir, "drv.vcxproj"));
        Assert.Throws<Exception>(() => DriverKit.Pick(dir, "app.vcxproj"));
        Assert.Throws<Exception>(() => DriverKit.Pick(dir, "../other.vcxproj"));
        File.WriteAllText(Path.Combine(dir, "drv.c"), "// METHOD_NEITHER in a comment\n#define IO CTL_CODE(1, 2, METHOD_NEITHER, FILE_ANY_ACCESS)\nNTSTATUS DriverEntry(PDRIVER_OBJECT d, PUNICODE_STRING r) {\n  p = ExAllocatePoolWithTag(NonPagedPoolNx, 8, 'a');\n}\n");
        var review = DriverKit.Review(dir);
        Assert.Equal([2, 2, 4, 0], review.Select(r => r.Line));
        Assert.Contains("DriverUnload", review[^1].Text);
    }

    // ------------------------------------------------------------------ the agent's tool

    [Fact]
    public async Task The_agent_only_gets_the_text_that_was_shown_and_accepted()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("camra-dump-").FullName, "a.dmp");
        File.WriteAllBytes(file, Kernel(0xD1, [0x10, 2, 0, Nv + 0x1234], []));
        var shown = new List<(string Kind, string Text)>();
        Task<string> Do(object args, bool yes) => DebugTools.Run(System.Text.Json.JsonSerializer.SerializeToNode(args)!, "", (k, t) => { shown.Add((k, t)); return Task.FromResult(yes); }, CancellationToken.None);
        var got = await Do(new { dump = file }, true);
        Assert.Equal([("send", got)], shown);
        Assert.Contains("nvlddmkm.sys", got);
        var no = await Do(new { dump = file }, false);
        Assert.DoesNotContain("nvlddmkm", no);
        shown.Clear();
        Assert.StartsWith("Refusé", await Do(new { dump = file, commands = new[] { ".shell dir" } }, true));
        File.WriteAllText(file, "secret");
        Assert.DoesNotContain("secret", await Do(new { dump = file }, true));
        Assert.Empty(shown);
    }

    [Fact]
    public void The_tool_is_not_offered_to_unattended_or_remote_turns()
    {
        static bool Offered(Session s, bool remote = false) { var d = new JsonArray(); DebugTools.AddTools(d, s, remote); return d.Count > 0; }
        Assert.True(Offered(new Session { Mode = "agent" }));
        Assert.False(Offered(new Session { Mode = "agent" }, remote: true));
        Assert.False(Offered(new Session { Mode = "agent", AutoApprove = true }));
        Assert.False(Offered(new Session { Mode = "chat" }));
        Assert.False(Offered(new Session { Mode = "plan" }));
    }
}
