using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class AutostartTests
{
    [TestMethod]
    public void DesktopEntry_QuotesPathAndEscapesQuotes()
    {
        var text = AutostartDocuments.DesktopEntry("C:\\Program Files\\Say\"input.exe");

        StringAssert.Contains(text, "Exec=\"C:\\\\Program Files\\\\Say\\\"input.exe\"");
        StringAssert.Contains(text, "X-GNOME-Autostart-enabled=true");
    }

    [TestMethod]
    public void LaunchAgent_EscapesXml()
    {
        var text = AutostartDocuments.LaunchAgent("/Apps/A&B<C>.app");

        StringAssert.Contains(text, "<string>me.netor.sayinput</string>");
        StringAssert.Contains(text, "<string>/Apps/A&amp;B&lt;C&gt;.app</string>");
        StringAssert.Contains(text, "<key>RunAtLoad</key>");
    }

    [TestMethod]
    public void FileAutostart_EnableWrites_DisableDeletes()
    {
        var root = Path.Combine(Path.GetTempPath(), "sayinput-autostart-" + Guid.NewGuid().ToString("N"));
        var path = AutostartDocuments.DesktopEntryPath(root);
        var autostart = new FileAutostart(path, AutostartDocuments.DesktopEntry, () => "/opt/sayinput");

        var enabled = autostart.Apply(true);
        Assert.IsTrue(enabled.Succeeded);
        StringAssert.Contains(File.ReadAllText(path), "Exec=\"/opt/sayinput\"");

        var disabled = autostart.Apply(false);
        Assert.IsTrue(disabled.Succeeded);
        Assert.IsFalse(File.Exists(path));
        Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void FileAutostart_MissingExecutable_DoesNotCreateFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "sayinput-autostart-" + Guid.NewGuid().ToString("N"));
        var path = AutostartDocuments.LaunchAgentPath(root);
        var autostart = new FileAutostart(path, AutostartDocuments.LaunchAgent, () => " ");

        var result = autostart.Apply(true);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    public void WindowsAutostart_Enable_PassesLogonTask()
    {
        var runner = new FakeRunner(_ => new CommandResult(0, "", ""));
        var autostart = new WindowsAutostart(runner, () => @"C:\Program Files\Sayinput.exe");

        var result = autostart.Apply(true);

        Assert.IsTrue(result.Succeeded);
        CollectionAssert.AreEqual(
            new[] { "/Create", "/TN", @"Netor\Sayinput", "/TR", "\"C:\\Program Files\\Sayinput.exe\"", "/SC", "ONLOGON", "/F" },
            runner.Calls[0].Arguments.ToArray());
    }

    [TestMethod]
    public void WindowsAutostart_EnableFailure_ReturnsErrorLine()
    {
        var runner = new FakeRunner(_ => new CommandResult(1, "", "Access is denied.\r\nMore"));
        var autostart = new WindowsAutostart(runner, () => "app.exe");

        var result = autostart.Apply(true);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("Access is denied. More", result.FailureReason);
    }

    [TestMethod]
    public void WindowsAutostart_DeleteMissingTask_Succeeds()
    {
        var runner = new FakeRunner(args =>
            args.Contains("/Query")
                ? new CommandResult(1, "", "cannot find")
                : new CommandResult(1, "", "cannot find"));
        var autostart = new WindowsAutostart(runner, () => "app.exe");

        Assert.IsTrue(autostart.Apply(false).Succeeded);
        Assert.AreEqual(2, runner.Calls.Count);
    }

    [TestMethod]
    public void WindowsAutostart_DeleteStillPresent_Fails()
    {
        var runner = new FakeRunner(args =>
            args.Contains("/Query")
                ? new CommandResult(0, "task", "")
                : new CommandResult(1, "", "denied"));
        var autostart = new WindowsAutostart(runner, () => "app.exe");

        var result = autostart.Apply(false);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("denied", result.FailureReason);
    }

    [TestMethod]
    public void PlatformAutostart_Linux_UsesXdgAutostart()
    {
        var home = Path.Combine(Path.GetTempPath(), "sayinput-home-" + Guid.NewGuid().ToString("N"));
        var autostart = PlatformAutostart.Create(false, false, true, home, () => "/usr/bin/sayinput", new FakeRunner(_ => new CommandResult(0, "", "")));

        Assert.IsTrue(autostart.Apply(true).Succeeded);
        Assert.IsTrue(File.Exists(AutostartDocuments.DesktopEntryPath(home)));
        Directory.Delete(home, recursive: true);
    }

    [TestMethod]
    public void PlatformAutostart_Unsupported_DisableIsSuccess()
    {
        var autostart = PlatformAutostart.Create(false, false, false, "home", () => "app", new FakeRunner(_ => new CommandResult(0, "", "")));

        Assert.IsFalse(autostart.Apply(true).Succeeded);
        Assert.IsTrue(autostart.Apply(false).Succeeded);
    }

    private sealed class FakeRunner : ICommandRunner
    {
        private readonly Func<IReadOnlyList<string>, CommandResult> _handle;

        public FakeRunner(Func<IReadOnlyList<string>, CommandResult> handle)
        {
            _handle = handle;
        }

        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public CommandResult Run(string fileName, IReadOnlyList<string> arguments)
        {
            Calls.Add((fileName, arguments));
            return _handle(arguments);
        }
    }
}
