using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>本地合成写 WAV，不播放。Windows 用系统语音，macOS 用 say，Linux 用 espeak-ng。</summary>
internal enum LocalSpeechKind
{
    /// <summary>Auto 的平台后备：Windows SAPI，macOS say，Linux espeak。</summary>
    PlatformFallback,

    /// <summary>只使用 Windows 系统语音。其他系统直接失败。</summary>
    WindowsSapiOnly,

    /// <summary>CrossPlatform 的本地后备。不用 Windows 系统语音。</summary>
    CrossPlatformLocal,
}

internal sealed class PlatformSpeechSynthesizer : ISpeechSynthesizer
{
    private const int MaxTextLength = 2_000;
    private readonly ISpeechCommandRunner _commands;
    private readonly LocalSpeechKind _kind;

    public PlatformSpeechSynthesizer(ISpeechCommandRunner commands, LocalSpeechKind kind)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _commands = commands;
        _kind = kind;
    }

    public string ActiveBackend => Describe();

    public async Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
            return null;

        var wavPath = Path.Combine(Path.GetTempPath(), "sayinput-tts-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            foreach (var command in Commands(text, options, wavPath))
            {
                var exit = await _commands.RunAsync(
                    command.FileName,
                    command.Arguments,
                    command.Environment,
                    command.StandardInput,
                    cancellationToken).ConfigureAwait(false);
                var audio = await ReadWavAsync(wavPath, cancellationToken).ConfigureAwait(false);
                if (exit == 0 && audio is not null)
                    return audio;
                TryDelete(wavPath);
            }

            return null;
        }
        finally
        {
            TryDelete(wavPath);
        }
    }

    private IEnumerable<SpeechCommand> Commands(string text, SynthesisOptions options, string wavPath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (_kind == LocalSpeechKind.CrossPlatformLocal)
                yield return Espeak("espeak-ng", text, options, wavPath);
            else
                yield return Sapi(text, options, wavPath);
            yield break;
        }

        if (_kind == LocalSpeechKind.WindowsSapiOnly)
            yield break;

        if (OperatingSystem.IsMacOS())
            yield return Say(text, options, wavPath);
        else if (OperatingSystem.IsLinux())
        {
            yield return Espeak("espeak-ng", text, options, wavPath);
            yield return Espeak("espeak", text, options, wavPath);
        }
    }

    private static SpeechCommand Say(string text, SynthesisOptions options, string wavPath)
    {
        var arguments = new List<string>
        {
            "-o", wavPath,
            "--file-format=WAVE",
            "--data-format=LEI16@16000",
            "-r", WordsPerMinute(options.Rate).ToString(),
        };
        if (!string.IsNullOrWhiteSpace(options.VoiceName))
        {
            arguments.Add("-v");
            arguments.Add(options.VoiceName);
        }

        arguments.Add(text);
        return new SpeechCommand("say", arguments, null, null);
    }

    private static SpeechCommand Espeak(string fileName, string text, SynthesisOptions options, string wavPath)
    {
        var arguments = new List<string>
        {
            "-w", wavPath,
            "-s", WordsPerMinute(options.Rate).ToString(),
        };
        if (!string.IsNullOrWhiteSpace(options.VoiceName))
        {
            arguments.Add("-v");
            arguments.Add(options.VoiceName);
        }

        arguments.Add(text);
        return new SpeechCommand(fileName, arguments, null, null);
    }

    private static SpeechCommand Sapi(string text, SynthesisOptions options, string wavPath)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SAYINPUT_TTS_WAV"] = wavPath,
            ["SAYINPUT_TTS_RATE"] = SapiRate(options.Rate).ToString(),
        };
        if (!string.IsNullOrWhiteSpace(options.VoiceName))
            environment["SAYINPUT_TTS_VOICE"] = options.VoiceName;

        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return new SpeechCommand(
            powershell,
            ["-NoProfile", "-NonInteractive", "-Command", SapiScript],
            environment,
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    private static async Task<SynthesizedAudio?> ReadWavAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (!WavPcm.TryParse(bytes, out _))
            return null;
        return new SynthesizedAudio(bytes, AudioFormat.WavPcm16);
    }

    private string Describe() => _kind switch
    {
        LocalSpeechKind.WindowsSapiOnly => "WindowsSapi",
        LocalSpeechKind.CrossPlatformLocal => OperatingSystem.IsLinux() || OperatingSystem.IsWindows() ? "Espeak" : "Say",
        _ => OperatingSystem.IsWindows() ? "WindowsSapi" : OperatingSystem.IsMacOS() ? "Say" : "Espeak",
    };

    internal static int WordsPerMinute(double rate) =>
        (int)Math.Clamp(Math.Round(175d * Math.Clamp(rate, 0.5, 2d)), 80d, 360d);

    internal static int SapiRate(double rate) =>
        (int)Math.Clamp(Math.Round((Math.Clamp(rate, 0.5, 2d) - 1d) * 10d), -10d, 10d);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private const string SapiScript =
        "$ErrorActionPreference = 'Stop'; " +
        "Add-Type -AssemblyName System.Speech; " +
        "$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer; " +
        "$synth.Rate = [int]$env:SAYINPUT_TTS_RATE; " +
        "if ($env:SAYINPUT_TTS_VOICE) { try { $synth.SelectVoice($env:SAYINPUT_TTS_VOICE) } catch { } }; " +
        "$synth.SetOutputToWaveFile($env:SAYINPUT_TTS_WAV); " +
        "$reader = New-Object System.IO.StreamReader([Console]::OpenStandardInput(), [System.Text.Encoding]::UTF8); " +
        "$synth.Speak($reader.ReadToEnd()); " +
        "$synth.Dispose()";

    private sealed record SpeechCommand(
        string FileName,
        IReadOnlyList<string> Arguments,
        IReadOnlyDictionary<string, string>? Environment,
        Stream? StandardInput);
}
