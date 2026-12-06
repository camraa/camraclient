using System.Runtime.CompilerServices;

namespace CamraClient.Tests;

static class TestSetup
{
    public static readonly string DataDir = Path.Combine(Path.GetTempPath(), "camra-tests-" + Guid.NewGuid().ToString("N")[..8]);

    // Store.Instance reads CAMRA_DATA_DIR once: point it at a throwaway folder before any test touches it
    [ModuleInitializer]
    internal static void Init()
    {
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable("CAMRA_DATA_DIR", DataDir);
        Environment.SetEnvironmentVariable("CAMRA_HOME", DataDir);
    }
}
