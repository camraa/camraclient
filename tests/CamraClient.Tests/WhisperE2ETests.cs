using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace CamraClient.Tests;

/// <summary>
/// Real transcription with the embedded whisper.cpp DLLs and the "base" model (downloaded, ~60 MB).
/// Runs only when CAMRA_WHISPER_E2E=1 (set in CI), so local test runs stay offline.
/// </summary>
[Collection("whisper")]
public class WhisperE2ETests
{
    [Fact]
    public async Task Transcribes_synthesized_speech()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_WHISPER_E2E") != "1") return;
        byte[] wav;
        using (var ms = new MemoryStream())
        {
            using (var synth = new SpeechSynthesizer())
            {
                synth.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak("Hello world. This is a dictation test.");
            }
            var pcm = ms.ToArray();
            using var outMs = new MemoryStream();
            using (var w = new BinaryWriter(outMs, System.Text.Encoding.ASCII, true))
            {
                w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8); w.Write("fmt "u8);
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
            }
            wav = outMs.ToArray();
        }
        var text = await LocalWhisper.Transcribe(wav, "en", "base", null, CancellationToken.None);
        Assert.Contains("test", text, StringComparison.OrdinalIgnoreCase);

        // live preview pass (small audio context, single segment, previous text as prompt) must also understand it
        var live = await LocalWhisper.Transcribe(wav, "en", "base", null, CancellationToken.None, "Hello world.", partial: true);
        Assert.Contains("test", live, StringComparison.OrdinalIgnoreCase);
    }
}
