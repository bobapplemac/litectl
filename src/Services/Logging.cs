using NLog;
using NLog.Config;
using NLog.Layouts;
using NLog.Targets;

namespace Litectl;

internal static class Logging
{
    // Log controlled event summaries only. Never pass request data, settings or exceptions to NLog.
    public static LogFactory Open(Settings settings, bool allowFiles, bool terminal)
    {
        var factory = new LogFactory();
        var config = new LoggingConfiguration(factory);
        var level = LogLevel.FromString(settings.Get<string>("logging.level"));
        if (level != LogLevel.Off)
        {
            if (!terminal)
                config.AddRule(level, LogLevel.Fatal, new ConsoleTarget("stderr") { StdErr = true, Layout = "${level} ${message}" });
            if (allowFiles && settings.Get<bool>("logging.file_enabled"))
            {
                var folder = Path.Combine(settings.DirectoryPath, "logs");
                Disk.MakeDirectory(folder);
                var path = Path.Combine(folder, "litectl-" + settings.Scope + ".log");
                config.AddRule(level, LogLevel.Fatal, new FileTarget("history")
                {
                    FileName = Layout.FromLiteral(path), Layout = "${longdate} ${level} ${message}",
                    ArchiveAboveSize = 1_048_576, MaxArchiveFiles = 3
                });
            }
        }
        factory.Configuration = config;
        return factory;
    }
}
