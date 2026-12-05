using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Cli;

/// <summary>
/// <c>--replay-wav</c>：用 WAV 文件跑一遍采集之后的整条链路，把结果打到控制台。
/// 没有麦克风的机器也能验证 VAD 切句、ASR、过滤与整理是否真的通。
/// 不做回填（需要前台输入框），不启动界面。
/// </summary>
internal static class ReplayCommand
{
    internal const string Argument = "--replay-wav";

    internal const string Usage =
        "用法: --replay-wav <wav> [--polish Light|Deep|Mail|GenZ|Tech|Spec|Review] " +
        "[--install <安装目录>] [--user-data <数据目录>] [--timeout 秒] [--verbose]";

    internal static int Run(string[] args)
    {
        var parsed = Parse(args);
        if (parsed.Error is not null)
        {
            Console.Error.WriteLine(parsed.Error);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var samples = WavSampleReader.TryRead(parsed.WavPath!, out var sampleRate, out var readError);
        if (samples is null)
        {
            Console.Error.WriteLine(readError);
            return 2;
        }

        var options = LoadOptions(parsed.UserDataDirectory!);
        using var factory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(parsed.Verbose ? LogLevel.Debug : LogLevel.Information);
            builder.AddProvider(new ConsoleLoggerProvider(parsed.Verbose));
        });

        var logger = factory.CreateLogger("Replay");
        logger.LogInformation(
            "[Replay] 音频 {Seconds:0.00} 秒 / {Rate} Hz，引擎 {Engine}，整理 {Mode}。",
            samples.Length / (double)sampleRate,
            sampleRate,
            options.Asr.Engine,
            parsed.Mode?.ToString() ?? "关闭");

        var paths = new PathResolver(parsed.InstallDirectory!, parsed.UserDataDirectory!);
        var pair = InProcessInferenceFactory.Create(options.Asr, options.Polish, paths, factory);
        try
        {
            return ExecuteAsync(parsed, options, paths, samples, sampleRate, pair, logger)
                .GetAwaiter()
                .GetResult();
        }
        finally
        {
            Release(pair.Asr);
        }
    }

    private static async Task<int> ExecuteAsync(
        ReplayArgs parsed,
        AppOptions options,
        PathResolver paths,
        float[] samples,
        int sampleRate,
        InProcessInferencePair pair,
        ILogger logger)
    {
        using var cts = new CancellationTokenSource(parsed.Timeout);
        try
        {
            logger.LogInformation("[Replay] 预热推理宿主…");
            await pair.Asr.WarmupAsync(cts.Token).ConfigureAwait(false);

            var silero = paths.ResolveInstall(Path.Combine("models", "silero_vad.onnx"));
            var runner = new AudioReplayRunner(options, pair.Asr, pair.Polish, silero, logger);
            var report = await runner.RunAsync(samples, sampleRate, parsed.Mode, cts.Token).ConfigureAwait(false);
            Print(report);
            return Judge(report);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"回放超时（{parsed.Timeout.TotalSeconds:0} 秒），已中断。");
            return 3;
        }
        catch (AsrLoadException ex)
        {
            Console.Error.WriteLine("转写引擎加载失败：" + ex.Message);
            return 3;
        }
        catch (AsrInferenceException ex)
        {
            Console.Error.WriteLine("转写推理失败：" + ex.Message);
            return 3;
        }
    }

    private static void Print(AudioReplayRunner.ReplayReport report)
    {
        Console.WriteLine();
        Console.WriteLine($"采样率    {report.SampleRate} Hz");
        Console.WriteLine($"音频时长  {report.AudioSeconds:0.00} 秒");
        Console.WriteLine($"切出段数  {report.Segments}");
        Console.WriteLine($"转写成功  {report.Transcribed}");
        if (report.Failure is not null)
        {
            Console.WriteLine($"失败原因  {report.Failure}");
        }

        Console.WriteLine();
        foreach (var item in report.Items)
        {
            var status = item.DropReason is null ? "OK" : item.DropReason.ToString();
            Console.WriteLine($"[{item.Index}] {status}");
            if (item.RawText.Length > 0)
            {
                Console.WriteLine("    原文  " + item.RawText);
            }

            if (!string.IsNullOrWhiteSpace(item.PolishedText))
            {
                Console.WriteLine("    整理  " + item.PolishedText);
            }
        }
    }

    /// <summary>
    /// 退出码：0 = 至少一段转写成功；1 = 切出段但全部被过滤；3 = 引擎失败；4 = 一段都没切出来。
    /// 没切出句子往往意味着 VAD 或门控有问题，不能当成「通过」。
    /// </summary>
    private static int Judge(AudioReplayRunner.ReplayReport report)
    {
        if (report.Failure is not null)
        {
            return 3;
        }

        if (report.Segments == 0)
        {
            Console.WriteLine("结论：没有切出任何句子。检查 VAD 阈值、静音判定与门控。");
            return 4;
        }

        if (report.Transcribed == 0)
        {
            // 空结果已单独归为 NoSpeech（不是引擎故障），结论要把两种可能都说清：
            // 音频太短被模型吐空，与阈值过滤。只提阈值会把排查方向带到错的一边。
            var noSpeech = report.Items.Count(x => x.DropReason == AudioReplayRunner.SegmentDropReason.NoSpeech);
            if (noSpeech == report.Segments)
            {
                Console.WriteLine("结论：每段都切出来了，但模型没吐出任何文字（NoSpeech）。这段音频太短或太泥，不是引擎故障。");
                return 1;
            }

            Console.WriteLine("结论：切出了句子但全部被过滤。检查峰值、有效字、置信度阈值。");
            return 1;
        }

        Console.WriteLine($"结论：通过，{report.Transcribed}/{report.Segments} 段转写成功。");
        return 0;
    }

    private static void Release(IAsrEngine asr)
    {
        try
        {
            // 转写引擎释放时连带释放共享宿主。
            asr.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // 释放失败不影响已经得出的退出码。
        }
    }

    private static AppOptions LoadOptions(string userData)
    {
        var options = new AppOptions();
        var configPath = Path.Combine(userData, "config.json");
        if (File.Exists(configPath))
        {
            try
            {
                options = new JsonAppSettings(
                    configPath,
                    [new V1ToV2ConfigMigrator()],
                    NullLogger<JsonAppSettings>.Instance,
                    // 回放只是读配置，不改用户盘：这里的 logger 是空实现，清掉了也没记录。
                    repairOnLoad: false).Current;
            }
            catch (Exception)
            {
                // 配置读不出来就用默认值：离线回放不该因为一份坏配置直接失败。
            }
        }

        // 回放固定走进程内：HTTP 与供应商都要外部进程，调试路径上不该再叠一层不确定性。
        return options.Asr.Engine == AsrEngineKind.InProcess
            ? options
            : options with { Asr = options.Asr with { Engine = AsrEngineKind.InProcess } };
    }

    private static ReplayArgs Parse(string[] args)
    {
        var result = new ReplayArgs();
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--install":
                    if (++i >= args.Length) return result.Fail("--install 缺少目录。");
                    result.InstallDirectory = args[i];
                    break;
                case "--user-data":
                    if (++i >= args.Length) return result.Fail("--user-data 缺少目录。");
                    result.UserDataDirectory = args[i];
                    break;
                case "--polish":
                    if (++i >= args.Length) return result.Fail("--polish 缺人格名。");
                    if (!Enum.TryParse<PolishMode>(args[i], ignoreCase: true, out var mode))
                    {
                        return result.Fail("未知人格：" + args[i]);
                    }

                    result.Mode = mode;
                    break;
                case "--timeout":
                    if (++i >= args.Length || !int.TryParse(args[i], out var seconds) || seconds < 1)
                    {
                        return result.Fail("--timeout 需要正整数秒。");
                    }

                    result.Timeout = TimeSpan.FromSeconds(seconds);
                    break;
                case "--verbose":
                    result.Verbose = true;
                    break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        return result.Fail("未知参数：" + args[i]);
                    }

                    if (result.WavPath is not null)
                    {
                        return result.Fail("只接受一个 WAV 路径。");
                    }

                    result.WavPath = args[i];
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(result.WavPath))
        {
            return result.Fail("缺少 WAV 路径。");
        }

        result.WavPath = Path.GetFullPath(result.WavPath);
        result.InstallDirectory = Path.GetFullPath(result.InstallDirectory ?? AppContext.BaseDirectory);
        result.UserDataDirectory = Path.GetFullPath(result.UserDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Sayinput"));
        return result;
    }

    private sealed class ReplayArgs
    {
        public string? WavPath { get; set; }

        public string? InstallDirectory { get; set; }

        public string? UserDataDirectory { get; set; }

        public PolishMode? Mode { get; set; }

        public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(15);

        public bool Verbose { get; set; }

        public string? Error { get; private set; }

        public ReplayArgs Fail(string error)
        {
            Error ??= error;
            return this;
        }
    }
}
