using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Hotwords;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class ScreenHotwordProviderTests
{
    [TestMethod]
    public async Task Refresh_Disabled_DoesNotReadScreen()
    {
        var screen = new ScriptedScreen("项目甲");
        var polish = new ScriptedPolish("项目甲");
        var provider = Create(screen, polish, enabled: false);

        await provider.RefreshScreenAsync(CancellationToken.None);

        Assert.AreEqual(0, screen.Calls);
        Assert.AreEqual(0, provider.Capture().ScreenTerms.Count);
    }

    [TestMethod]
    public async Task Refresh_SameText_CallsModelOnce()
    {
        var screen = new ScriptedScreen("项目甲", "项目甲");
        var polish = new ScriptedPolish("项目甲");
        var clock = new ManualClock();
        var provider = Create(screen, polish, clock: clock);

        await provider.RefreshScreenAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(10));
        await provider.RefreshScreenAsync(CancellationToken.None);

        Assert.AreEqual(2, screen.Calls);
        Assert.AreEqual(1, polish.Calls);
        CollectionAssert.AreEqual(new[] { "项目甲" }, provider.Capture().ScreenTerms.ToArray());
    }

    [TestMethod]
    public async Task Refresh_WithinInterval_DoesNotReadAgain()
    {
        var screen = new ScriptedScreen("项目甲", "项目乙");
        var polish = new ScriptedPolish("项目甲");
        var provider = Create(screen, polish, clock: new ManualClock());

        await provider.RefreshScreenAsync(CancellationToken.None);
        await provider.RefreshScreenAsync(CancellationToken.None);

        Assert.AreEqual(1, screen.Calls);
    }

    [TestMethod]
    public async Task Refresh_ReadFailed_ClearsPreviousTerms()
    {
        var screen = new ScriptedScreen("项目甲", null);
        var polish = new ScriptedPolish("项目甲");
        var clock = new ManualClock();
        var provider = Create(screen, polish, clock: clock);
        await provider.RefreshScreenAsync(CancellationToken.None);

        clock.Advance(TimeSpan.FromSeconds(10));
        await provider.RefreshScreenAsync(CancellationToken.None);

        Assert.AreEqual(0, provider.Capture().ScreenTerms.Count);
    }

    [TestMethod]
    public async Task Refresh_ModelUnavailable_DoesNotExtract()
    {
        var screen = new ScriptedScreen("项目甲");
        var polish = new ScriptedPolish("项目甲") { IsAvailable = false };
        var provider = Create(screen, polish);

        await provider.RefreshScreenAsync(CancellationToken.None);

        Assert.AreEqual(0, polish.Calls);
        Assert.AreEqual(0, provider.Capture().ScreenTerms.Count);
    }

    [TestMethod]
    public async Task GetBiasTerms_PutsScreenBeforeStatic()
    {
        var root = Path.Combine(Path.GetTempPath(), "sayinput-screen-" + Guid.NewGuid().ToString("N"));
        var user = Path.Combine(root, "user");
        Directory.CreateDirectory(user);
        try
        {
            File.WriteAllText(Path.Combine(user, "terms.txt"), "静态词\n");
            var provider = Create(new ScriptedScreen("窗口甲"), new ScriptedPolish("屏幕词"), userData: user);
            var actual = (await provider.GetBiasTermsAsync(CancellationToken.None)).ToArray();

            Assert.IsTrue(Array.IndexOf(actual, "屏幕词") > Array.IndexOf(actual, "发送"));
            Assert.IsTrue(Array.IndexOf(actual, "静态词") > Array.IndexOf(actual, "屏幕词"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FileHotwordProvider Create(
        ScriptedScreen screen,
        ScriptedPolish polish,
        bool enabled = true,
        ManualClock? clock = null,
        string? userData = null)
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-screen-install");
        Directory.CreateDirectory(install);
        userData ??= install;
        var options = new AppOptions
        {
            Hotwords = new HotwordOptions
            {
                ScreenEnabled = enabled,
                ScreenScanIntervalSeconds = 10,
                ScreenMaxTerms = 20,
                StaticFile = "terms.txt",
            },
        };
        return new FileHotwordProvider(
            new MemorySettings(options),
            new PathResolver(install, userData),
            new BiasComposer(),
            screen,
            polish,
            clock);
    }

    private sealed class ScriptedScreen : IScreenTextSource
    {
        private readonly Queue<string?> _results;

        public ScriptedScreen(params string?[] results) => _results = new Queue<string?>(results);

        public int Calls { get; private set; }

        public string ReadForegroundText(int nodeCap, int maxChars)
        {
            _ = nodeCap;
            _ = maxChars;
            Calls++;
            if (_results.Count == 0)
            {
                return string.Empty;
            }

            var next = _results.Dequeue();
            if (next is null)
            {
                throw new IOException("屏幕读取失败。");
            }

            return next;
        }
    }

    private sealed class ScriptedPolish : IPolishEngine
    {
        private readonly string _terms;

        public ScriptedPolish(string terms) => _terms = terms;

        public bool IsAvailable { get; set; } = true;

         public int Calls { get; private set; }

         public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct)
        {
            _ = text;
            _ = systemPrompt;
            _ = maxTokens;
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(_terms);
        }

        public Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    private sealed class MemorySettings : IAppSettings
    {
        public MemorySettings(AppOptions current) => Current = current;

        public AppOptions Current { get; private set; }

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            return Task.CompletedTask;
        }

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
