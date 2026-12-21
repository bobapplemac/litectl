using System.Reflection;

namespace Litectl;

internal static class Program
{
    public static readonly string Revision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static int Main(string[] args) => 1;
}
