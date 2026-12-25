using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace CamraClient;

/// <summary>
/// Offline dictation with whisper.cpp (Whisper.net). The native DLLs are embedded in the exe and extracted on first use;
/// the model is downloaded once to %LOCALAPPDATA%\CamraClient\whisper\models.
/// </summary>
public static class LocalWhisper
{
    public sealed record Model(string Id, string Label, string File, int SizeMb, string Sha256);

    // SHA-256 of each file at the pinned revision below (Hugging Face API, 16/12/2026)
    public static readonly Model[] Models =
    [
        new("base", "Rapide (base)", "ggml-base-q5_1.bin", 60, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"),
        new("small", "Équilibré (small, recommandé)", "ggml-small-q5_1.bin", 190, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
        new("turbo", "Précis (large-v3-turbo)", "ggml-large-v3-turbo-q5_0.bin", 575, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2"),
    ];

    const string RuntimeVersion = "1.9.1";

    static string ModelBaseUrl => Environment.GetEnvironmentVariable("CAMRA_WHISPER_URL") is { Length: > 0 } u ? u.TrimEnd('/')
        : "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1"; // pinned: the files cannot change under us

    static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamraClient", "whisper");
    static string ModelsDir => Path.Combine(Root, "models");

    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(30) };
    static readonly SemaphoreSlim Gate = new(1, 1);
    static WhisperFactory? _factory;
    static string _factoryPath = "";
    static bool _nativeReady;

    public static Model Find(string id) => Models.FirstOrDefault(m => m.Id == id) ?? Models[1];
    public static string ModelPath(string id) => Path.Combine(ModelsDir, Find(id).File);
    public static bool IsInstalled(string id) => File.Exists(ModelPath(id));

    public static JsonObject Status(string id)
    {
        var m = Find(id);
        var arr = new JsonArray();
        foreach (var x in Models)
            arr.Add(new JsonObject { ["id"] = x.Id, ["label"] = $"{x.Label}, {x.SizeMb} Mo", ["installed"] = IsInstalled(x.Id) });
        return new JsonObject { ["model"] = m.Id, ["installed"] = IsInstalled(m.Id), ["sizeMb"] = m.SizeMb, ["models"] = arr };
    }

    /// <summary>Downloads the model if it is missing. progress gets 0..1.</summary>
    public static async Task<string> EnsureModel(string id, Action<double>? progress, CancellationToken ct)
    {
        var m = Find(id);
        var path = ModelPath(id);
        if (File.Exists(path)) return path;
        await Gate.WaitAsync(ct);
        try
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(ModelsDir);
            var tmp = path + ".part";
            for (int i = 1; ; i++)
            {
                try { await Download(m, tmp, progress, ct); break; }
                // the host sometimes answers 502 or 504, or cuts the download: up to three tries
                catch (Exception ex) when (i < 3 && !ct.IsCancellationRequested && ex is (HttpRequestException or IOException)) { await Task.Delay(TimeSpan.FromSeconds(3 * i), ct); }
                catch (HttpRequestException ex) when (ex.StatusCode != null) { throw new Exception($"Téléchargement du modèle de dictée impossible (HTTP {(int)ex.StatusCode})."); }
            }
            string hash;
            await using (var fs = File.OpenRead(tmp))
                hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (hash != m.Sha256)
            {
                try { File.Delete(tmp); } catch { }
                throw new Exception("Le modèle de dictée téléchargé est abîmé (SHA-256) : réessaie.");
            }
            File.Move(tmp, path, true);
            progress?.Invoke(1);
            return path;
        }
        finally { Gate.Release(); }
    }

    static async Task Download(Model m, string tmp, Action<double>? progress, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ModelBaseUrl}/{m.File}");
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)res.StatusCode >= 500) throw new HttpRequestException(null, null, res.StatusCode);
        if (!res.IsSuccessStatusCode) throw new Exception($"Téléchargement du modèle de dictée impossible (HTTP {(int)res.StatusCode}).");
        var total = res.Content.Headers.ContentLength ?? m.SizeMb * 1_000_000L;
        await using var src = await res.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(tmp);
        var buf = new byte[1 << 16];
        long done = 0, lastTick = 0; int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (done - lastTick > 2_000_000) { lastTick = done; progress?.Invoke(Math.Min(1, (double)done / total)); }
        }
        if (done < 1_000_000) throw new Exception("Le modèle de dictée téléchargé est incomplet.");
    }

    /// <summary>Extracts the embedded whisper.cpp DLLs to Root/&lt;version&gt;/runtimes/win-x64 and points Whisper.net at them.</summary>
    static void EnsureNative()
    {
        if (_nativeReady) return;
#if !WINDOWS
        // the libraries sit next to the program (runtimes/<system>), nothing to extract
        RuntimeOptions.LibraryPath = Path.Combine(AppContext.BaseDirectory, "whisper");
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
        _nativeReady = true;
#else
        var baseDir = Path.Combine(Root, RuntimeVersion);
        var dir = Path.Combine(baseDir, "runtimes", "win-x64");
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("whisper/", StringComparison.Ordinal)))
        {
            var target = Path.Combine(dir, name["whisper/".Length..]);
            using var rs = asm.GetManifestResourceStream(name)!;
            if (File.Exists(target) && new FileInfo(target).Length == rs.Length) continue;
            using var fs = File.Create(target);
            rs.CopyTo(fs);
        }
        if (!File.Exists(Path.Combine(dir, "whisper.dll"))) throw new Exception("Moteur de dictée absent de l'application (whisper.dll).");
        RuntimeOptions.LibraryPath = Path.Combine(baseDir, "whisper.dll"); // Whisper.net searches <dir of this path>/runtimes/win-x64
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
        _nativeReady = true;
#endif
    }

    /// <summary>Whisper encodes a 30 s window (1500 frames) whatever the length. For a live preview of a few seconds,
    /// a smaller audio context is several times faster; the final pass keeps the full window for accuracy.</summary>
    public static int PartialAudioContext(double seconds) =>
        Math.Clamp((int)Math.Ceiling((seconds + 2) * 50 / 64.0) * 64, 384, 1500);

    /// <summary>Length in seconds of a 16-bit PCM WAV (44-byte header), used to size the live-preview context.</summary>
    public static double WavSeconds(byte[] wav)
    {
        if (wav.Length < 44) return 0;
        var rate = BitConverter.ToInt32(wav, 24);
        var ch = Math.Max((short)1, BitConverter.ToInt16(wav, 22));
        return rate > 0 ? (wav.Length - 44) / 2.0 / ch / rate : 0;
    }

    /// <summary>Loads the native DLLs and the model (call with Gate held).</summary>
    static void LoadFactory(string path)
    {
        EnsureNative();
        if (_factory != null && _factoryPath == path) return;
        _factory?.Dispose();
        _factory = null;
        try { _factory = WhisperFactory.FromPath(path); }
        catch
        {
            // unreadable model file (cut download from an older version...): delete it so the next try downloads it again
            _factoryPath = "";
            try { File.Delete(path); } catch { }
            throw;
        }
        _factoryPath = path;
    }

    /// <summary>
    /// Called when a dictation starts: loads the model in the background while the user begins to speak,
    /// so the first live words do not wait for it. Never downloads; returns false when the model is not there.
    /// </summary>
    public static async Task<bool> Warmup(string modelId)
    {
        var path = ModelPath(modelId);
        if (!File.Exists(path)) return false;
        if (_factory != null && _factoryPath == path) return true;
        await Gate.WaitAsync();
        try { await Task.Run(() => LoadFactory(path)); return true; }
        catch { return false; }
        finally { Gate.Release(); }
    }

    public static async Task<string> Transcribe(byte[] wav, string lang, string modelId, Action<double>? download, CancellationToken ct,
        string prompt = "", bool partial = false)
    {
        var path = await EnsureModel(modelId, download, ct);
        await Gate.WaitAsync(ct);
        try
        {
            LoadFactory(path);
            var lang2 = string.IsNullOrEmpty(lang) ? "auto" : lang[..Math.Min(2, lang.Length)].ToLowerInvariant();
            var b = _factory.CreateBuilder()
                .WithLanguage(lang2)
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8));
            prompt = (prompt ?? "").Trim();
            if (prompt.Length > 200) prompt = prompt[^200..]; // the end of what was already said is enough context
            if (prompt != "") b = b.WithPrompt(prompt);
            if (partial) b = b.WithSingleSegment().WithNoContext().WithAudioContextSize(PartialAudioContext(WavSeconds(wav)));
            await using var proc = b.Build();
            using var ms = new MemoryStream(wav);
            var sb = new StringBuilder();
            await foreach (var seg in proc.ProcessAsync(ms, ct)) sb.Append(seg.Text);
            return Clean(sb.ToString());
        }
        finally { Gate.Release(); }
    }

    // Whisper invents these on silence or noise (subtitle credits from its training data).
    static readonly Regex Hallucination = new(
        @"^\s*[\(\[]?\s*(sous-titr\w*.*|merci d'avoir regardé.*|thanks? for watching.*|subtitles by.*|musique|music|silence|applaudissements)\s*[\)\]]?\s*[.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Clean(string text)
    {
        var t = Regex.Replace(text, @"\[(BLANK_AUDIO|MUSIC|SILENCE|NOISE)\]|\((musique|bruit|silence)\)", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return Hallucination.IsMatch(t) ? "" : t;
    }
}
