using System.Diagnostics;
using CamraClient;
using Xunit.Abstractions;

namespace CamraClient.Tests;

/// <summary>With the real tools of Microsoft, where they are installed (they are on the CI): cdb.exe, MSBuild and the WDK.</summary>
public class DebugWindowsTests(ITestOutputHelper log)
{
    static async Task Cdb(params string[] args)
    {
        var psi = new ProcessStartInfo(Debugger.Cdb()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromMinutes(2));
        await p.WaitForExitAsync();
    }

    [Fact]
    public async Task A_running_program_is_read_and_goes_on_and_its_dump_too()
    {
        if (Debugger.Cdb() == "") { log.WriteLine("cdb.exe absent : test sauté"); return; }
        using var p = Process.Start(new ProcessStartInfo("ping.exe", "-n 600 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            await Task.Delay(1500);
            var text = await Debugger.ReadProcess(p.Id, p.Threads[0].Id, null, CancellationToken.None);
            log.WriteLine(text);
            Assert.Contains("rip=", text);
            // the code after the stop starts at the stop itself, on another thread too
            foreach (ProcessThread th in p.Threads)
            {
                var t = await Debugger.ReadProcess(p.Id, th.Id, ["r rip", "u @$ip L1"], CancellationToken.None);
                log.WriteLine(t);
                var rip = System.Text.RegularExpressions.Regex.Match(t, "rip=([0-9a-f]{16})").Groups[1].Value;
                Assert.NotEqual("", rip);
                Assert.Contains(rip, t[(t.IndexOf("> u", StringComparison.Ordinal))..].Replace("`", ""));
            }
            Assert.Contains("ntdll", text);
            Assert.StartsWith("ping.exe", text, StringComparison.OrdinalIgnoreCase);
            Assert.False(p.HasExited);

            var dir = Directory.CreateTempSubdirectory("camra-dmp-").FullName;
            foreach (var kind in new[] { "/m", "/ma" })
            {
                var file = Path.Combine(dir, kind[1..] + ".dmp");
                await Cdb("-pv", "-p", p.Id.ToString(), "-c", $".dump {kind} {file}; qd");
                var d = Dump.Open(file);
                log.WriteLine(d.Excerpt());
                Assert.Equal("ping.exe", d.Process, ignoreCase: true);
                Assert.Contains(d.Modules, m => m.Name.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase));
                Assert.NotEmpty(d.Registers);
                Assert.Contains(d.Stack, s => s.Where.StartsWith("ntdll", StringComparison.OrdinalIgnoreCase) || s.Where.StartsWith("kernel", StringComparison.OrdinalIgnoreCase));
            }
            Assert.Contains("ntdll", await Debugger.ReadDump(Path.Combine(dir, "m.dmp"), ["lm", "k"], CancellationToken.None));
            Assert.False(p.HasExited);
        }
        finally { p.Kill(); }
    }

    [Fact]
    public async Task A_real_driver_project_is_built_and_its_mistakes_explained()
    {
        var dir = Directory.CreateTempSubdirectory("camra-drv-").FullName;
        var st = await DriverKit.Status(dir, CancellationToken.None);
        log.WriteLine(st.ToJsonString());
        if (!st["vs"]!.GetValue<bool>() || st["wdk"]!.ToString() == "" || !st["link"]!.GetValue<bool>()) { log.WriteLine("WDK absent : test sauté"); return; }
        File.WriteAllText(Path.Combine(dir, "essai.vcxproj"), $"""
            <Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup Label="ProjectConfigurations"><ProjectConfiguration Include="Debug|x64"><Configuration>Debug</Configuration><Platform>x64</Platform></ProjectConfiguration></ItemGroup>
              <PropertyGroup Label="Globals"><ProjectGuid>{"{0F6A3B1C-6C4B-4B55-9C0B-6C1C0F1A2B3C}"}</ProjectGuid><TemplateGuid>{"{dd38f7fc-d7bd-488b-9242-7d8754cde80d}"}</TemplateGuid><WindowsTargetPlatformVersion>{st["wdk"]}</WindowsTargetPlatformVersion></PropertyGroup>
              <Import Project="$(VCTargetsPath)\Microsoft.Cpp.Default.props" />
              <PropertyGroup Label="Configuration"><TargetVersion>Windows10</TargetVersion><UseDebugLibraries>true</UseDebugLibraries><PlatformToolset>WindowsKernelModeDriver10.0</PlatformToolset><ConfigurationType>Driver</ConfigurationType><DriverType>WDM</DriverType><SpectreMitigation>false</SpectreMitigation></PropertyGroup>
              <Import Project="$(VCTargetsPath)\Microsoft.Cpp.props" />
              <PropertyGroup><SignMode>Off</SignMode><EnableInf2cat>false</EnableInf2cat></PropertyGroup>
              <ItemGroup><ClCompile Include="essai.c" /></ItemGroup>
              <Import Project="$(VCTargetsPath)\Microsoft.Cpp.targets" />
            </Project>
            """);
        const string good = "#include <ntddk.h>\nDRIVER_UNLOAD DriverUnload;\nVOID DriverUnload(PDRIVER_OBJECT d) { UNREFERENCED_PARAMETER(d); }\nDRIVER_INITIALIZE DriverEntry;\nNTSTATUS DriverEntry(PDRIVER_OBJECT d, PUNICODE_STRING r) {\n  UNREFERENCED_PARAMETER(r);\n  d->DriverUnload = DriverUnload;\n  return STATUS_SUCCESS;\n}\n";
        File.WriteAllText(Path.Combine(dir, "essai.c"), good.Replace("  return", "  { PVOID p = ExAllocatePoolWithTag(NonPagedPoolNx, 8, 'a'); if (p) ExFreePool(p); }\n  VirtualAlloc(0, 1, 0, 0);\n  return"));
        var bad = await DriverKit.Build(dir, "", "Debug", "x64", false, CancellationToken.None);
        log.WriteLine(bad["text"]!.ToString());
        if (bad["text"]!.ToString().Contains("DriverKit.Build.Tasks")) { log.WriteLine("WDK trop ancien pour ce Visual Studio : test sauté"); return; }
        Assert.False(bad["ok"]!.GetValue<bool>());
        Assert.True(bad["errors"]!.GetValue<int>() > 0);
        Assert.Contains("ExAllocatePool2", bad["text"]!.ToString());
        Assert.Contains("mode utilisateur", bad["text"]!.ToString());
        File.WriteAllText(Path.Combine(dir, "essai.c"), good);
        var ok = await DriverKit.Build(dir, "", "Debug", "x64", true, CancellationToken.None);
        log.WriteLine(ok["text"]!.ToString());
        Assert.True(ok["ok"]!.GetValue<bool>());
    }
}
