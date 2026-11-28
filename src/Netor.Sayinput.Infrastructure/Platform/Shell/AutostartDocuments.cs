using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>macOS 与 Linux 自启文件的纯文本。不访问磁盘。</summary>
internal static class AutostartDocuments
{
    public const string Label = "me.netor.sayinput";

    public static string LaunchAgentPath(string homeDirectory) =>
        Path.Combine(homeDirectory, "Library", "LaunchAgents", Label + ".plist");

    public static string DesktopEntryPath(string homeDirectory) =>
        Path.Combine(homeDirectory, ".config", "autostart", Label + ".desktop");

    public static string LaunchAgent(string executable)
    {
        var path = Xml(executable);
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n"
            + "<plist version=\"1.0\">\n"
            + "<dict>\n"
            + "  <key>Label</key>\n"
            + "  <string>" + Label + "</string>\n"
            + "  <key>ProgramArguments</key>\n"
            + "  <array>\n"
            + "    <string>" + path + "</string>\n"
            + "  </array>\n"
            + "  <key>RunAtLoad</key>\n"
            + "  <true/>\n"
            + "</dict>\n"
            + "</plist>\n";
    }

    public static string DesktopEntry(string executable)
    {
        var builder = new StringBuilder();
        builder.AppendLine("[Desktop Entry]");
        builder.AppendLine("Type=Application");
        builder.AppendLine("Version=1.0");
        builder.AppendLine("Name=Netor Sayinput");
        builder.Append("Exec=").AppendLine(QuoteExec(executable));
        builder.AppendLine("Terminal=false");
        builder.AppendLine("X-GNOME-Autostart-enabled=true");
        return builder.ToString();
    }

    public static string QuoteExec(string executable)
    {
        var escaped = executable.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return "\"" + escaped + "\"";
    }

    public static string QuoteTaskCommand(string executable) =>
        "\"" + executable.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string Xml(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}
