using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 启动自检必须按实际读文件的位置裁剪必需资产。回归背景：旧实现无条件列出本地 ASR、mmproj、
/// LoRA 与全部提示词，纯线上用户即使根本不加载这些文件，一启动也会被「模型缺失」弹窗拦住，
/// 并且因为自检未通过，连预热都不发起。
/// <para>
/// 裁剪边界必须贴着真实依赖走，两个方向都会错：裁太松，纯线上用户被无关资产拦住；
/// 裁太紧，HTTP 子进程或本地整理真正运行时才发现文件缺失，而启动自检已经放行，
/// 用户看到的是运行期报错而不是启动提示。
/// </para>
/// </summary>
[TestClass]
public sealed class ModelAssetCatalogTests
{
    private static AppOptions Options(AsrEngineKind asr, PolishEngineKind polish) => new()
    {
        Asr = new AsrOptions { Engine = asr },
        Polish = new PolishOptions { Engine = polish, LoraDir = "polish_lora" },
    };

    [TestMethod]
    public void 进程内转写加本地整理_要求全套本地资产()
    {
        var keys = Keys(Options(AsrEngineKind.InProcess, PolishEngineKind.Local));

        CollectionAssert.Contains(keys, "asr");
        CollectionAssert.Contains(keys, "mmproj");
        CollectionAssert.Contains(keys, "vad");
        CollectionAssert.Contains(keys, "lora");
        CollectionAssert.Contains(keys, "lora-multi");
        CollectionAssert.Contains(keys, "prompt-basic");
    }

    [TestMethod]
    public void 供应商转写加本地整理_仍要求权重因为本地整理复用同一个宿主()
    {
        var keys = Keys(Options(AsrEngineKind.Provider, PolishEngineKind.Local));

        // LlamaInProcessHost.LoadCore 没有「只加载整理」的分支，它无条件读 ASR 主模型与 mmproj。
        // 转写走供应商不代表这两份权重能缺：本地整理要的就是同一个宿主。
        CollectionAssert.Contains(keys, "asr");
        CollectionAssert.Contains(keys, "mmproj");

        CollectionAssert.Contains(keys, "vad");
        CollectionAssert.Contains(keys, "lora");
        CollectionAssert.Contains(keys, "lora-multi");
        CollectionAssert.Contains(keys, "prompt-basic");
    }

    [TestMethod]
    public void 纯线上_只要求_VAD_与提示词()
    {
        var keys = Keys(Options(AsrEngineKind.Provider, PolishEngineKind.Online));

        CollectionAssert.DoesNotContain(keys, "asr");
        CollectionAssert.DoesNotContain(keys, "mmproj");
        CollectionAssert.DoesNotContain(keys, "lora");
        CollectionAssert.DoesNotContain(keys, "lora-multi");

        // 切句仍然要用本地 VAD。
        CollectionAssert.Contains(keys, "vad");

        // 线上整理也从本地读人格提示词（OnlinePolishEngine → PolishPromptCatalog），不能裁。
        CollectionAssert.Contains(keys, "prompt-basic");
        CollectionAssert.Contains(keys, "prompt-review");

        CollectionAssert.AreEqual(
            new[]
            {
                "vad",
                "prompt-basic",
                "prompt-deep",
                "prompt-mail",
                "prompt-genz",
                "prompt-tech",
                "prompt-spec",
                "prompt-review",
            },
            keys);
    }

    [TestMethod]
    public void HTTP转写加本地整理_要求权重因为llama_server要主模型与mmproj()
    {
        var keys = Keys(Options(AsrEngineKind.Http, PolishEngineKind.Local));

        // Http 不是线上：它拉起本地 llama-server，StartProcess 传 -m 与 --mmproj 并检查文件存在。
        // LoRA 也通过 --lora 挂载本地文件。
        CollectionAssert.Contains(keys, "asr");
        CollectionAssert.Contains(keys, "mmproj");
        CollectionAssert.Contains(keys, "lora");
        CollectionAssert.Contains(keys, "lora-multi");
        CollectionAssert.Contains(keys, "prompt-basic");
        CollectionAssert.Contains(keys, "vad");
    }

    [TestMethod]
    public void HTTP转写加线上整理_仍要求权重但不要求_LoRA()
    {
        var keys = Keys(Options(AsrEngineKind.Http, PolishEngineKind.Online));

        CollectionAssert.Contains(keys, "asr");
        CollectionAssert.Contains(keys, "mmproj");
        CollectionAssert.DoesNotContain(keys, "lora");
        CollectionAssert.DoesNotContain(keys, "lora-multi");
        CollectionAssert.Contains(keys, "prompt-basic");
    }

    private static string[] Keys(AppOptions options) =>
        ModelAssetCatalog.Create(options, manifest: null).Select(static asset => asset.Key).ToArray();
}
