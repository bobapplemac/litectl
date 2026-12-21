using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Litectl;

internal static class Disk
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        WriteIndented = true
    };

    public const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static void MakeDirectory(string directory)
    {
        if (OperatingSystem.IsLinux()) Directory.CreateDirectory(directory, Private | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(directory);
    }

    private static FileStream Open(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Share = FileShare.None, Access = FileAccess.ReadWrite };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = Private;
        return new FileStream(path, options);
    }

    public static void Write(string path, string content)
    {
        string directory = Path.GetDirectoryName(path)!;
        MakeDirectory(directory);
        string temp = Path.Combine(directory, ".litectl-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = Open(temp, FileMode.CreateNew))
            {
                stream.Write(Encoding.UTF8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static async Task<FileStream> Acquire(string directory, CancellationToken token, int timeoutMs = 5000)
    {
        MakeDirectory(directory);
        long start = Environment.TickCount64;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return Open(Path.Combine(directory, "litectl.lock"), FileMode.OpenOrCreate); }
            catch (IOException)
            {
                if (Environment.TickCount64 - start >= timeoutMs)
                    throw new ConfigurationError("Another litectl operation holds the lock or the lock is inaccessible.");
                await Task.Delay(75, token);
            }
        }
    }
}
