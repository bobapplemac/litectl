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

    public static void Write(string path, string content, bool overwrite = true)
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
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    private sealed class Lease(FileStream local, FileStream? installed) : IDisposable
    {
        public void Dispose()
        {
            local.Dispose();
            installed?.Dispose();
        }
    }

    // On Linux FileShare.Read takes a shared flock. The installer uses an exclusive flock
    // on the same protected file across all configuration directories.
    private static IDisposable LeaseFor(FileStream local)
    {
        FileStream? installed = null;
        try
        {
            if (Environment.ProcessPath == "/opt/litectl/litectl")
            {
                installed = File.Open("/opt/litectl/.install.lock", FileMode.Open, FileAccess.Read, FileShare.Read);
                var marker = File.ReadAllText("/opt/litectl/.litectl").Trim().Split(' ');
                if (marker.Length != 2 || marker[1] != Program.Revision)
                    throw new ConfigurationError("Installed revision changed. Restart litectl.");
            }
            return new Lease(local, installed);
        }
        catch
        {
            installed?.Dispose();
            local.Dispose();
            throw;
        }
    }

    public static async Task<IDisposable> Acquire(string directory, CancellationToken token, int timeoutMs = 5000)
    {
        MakeDirectory(directory);
        long start = Environment.TickCount64;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return LeaseFor(Open(Path.Combine(directory, "litectl.lock"), FileMode.OpenOrCreate)); }
            catch (IOException)
            {
                if (Environment.TickCount64 - start >= timeoutMs)
                    throw new ConfigurationError("Another litectl operation holds the lock or the lock is inaccessible.");
                await Task.Delay(75, token);
            }
        }
    }
}
