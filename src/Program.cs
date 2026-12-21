using System.Reflection;

namespace Litectl;

internal static class Program
{
    public static readonly string Revision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 || Console.IsInputRedirected || Console.IsOutputRedirected) return 2;
        using var client = ModelApi.OpenClient(null);
        return await new ConsoleUI.Tui(Settings.Load(null), client).Run(default);
    }
}
