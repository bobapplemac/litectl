using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Litectl;

internal sealed class Releases(HttpClient http, string current)
{
    private const string Repository = "bobapplemac/litectl";
    private const string Api = "https://api.github.com/repos/" + Repository + "/releases";
    private const int BinaryLimit = 256 * 1024 * 1024;
    private static readonly string[] AssetHosts = ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"];

    public static long Number(string? tag) => tag != null && Regex.IsMatch(tag, @"^r[1-9][0-9]{0,17}\z")
        ? long.Parse(tag.AsSpan(1), CultureInfo.InvariantCulture) : 0;

    public static string Installer()
    {
        using var stream = typeof(Releases).Assembly.GetManifestResourceStream("Litectl.install.sh")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Pin(string script)
    {
        const string begin = "-----BEGIN PUBLIC KEY-----", end = "-----END PUBLIC KEY-----";
        var start = script.IndexOf(begin, StringComparison.Ordinal);
        var finish = script.IndexOf(end, StringComparison.Ordinal);
        if (start < 0 || finish <= start) throw new ConfigurationError("The release signing pin has not been provisioned in this build.");
        return script[start..(finish + end.Length)];
    }

    public async Task<string?> Find(string? requested, CancellationToken token)
    {
        if (requested != null && Number(requested) == 0) throw new ConfigurationError("Expected a revision like r1.");
        string? latest = null;
        for (int page = 1; page <= 1000; page++)
        {
            var uri = new Uri($"{Api}?per_page=100&page={page}");
            using var buffer = new MemoryStream();
            await Download(uri, buffer, 16 * 1024 * 1024, token);
            using var doc = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false });
            var items = doc.RootElement;
            if (items.ValueKind != JsonValueKind.Array) throw new ConfigurationError("Invalid GitHub release list.");
            foreach (var item in items.EnumerateArray())
            {
                var tag = Deployment.Text(item, "tag_name");
                if (Deployment.Boolean(item, "draft") != false || Number(tag) == 0) continue;
                if (requested == tag) return requested;
                if (Deployment.Boolean(item, "prerelease") == false && Number(tag) > Number(latest)) latest = tag;
            }
            if (items.GetArrayLength() < 100)
            {
                if (requested != null) throw new ConfigurationError("No published release with this revision.");
                return latest;
            }
        }
        throw new ConfigurationError("GitHub pagination limit reached.");
    }

    public static string ArchitectureName() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 when OperatingSystem.IsLinux() => "litectl-linux-x64",
        Architecture.Arm64 when OperatingSystem.IsLinux() => "litectl-linux-arm64",
        _ => throw new ConfigurationError("Updates support Linux x64 and ARM64.")
    };

    public static string VerifyManifest(byte[] manifest, byte[] signature, string pin, string tag, string asset)
    {
        using var signing = RSA.Create();
        signing.ImportFromPem(pin);
        if (!signing.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new ConfigurationError("Invalid release signature.");
        var lines = Encoding.ASCII.GetString(manifest).Split('\n');
        if (Number(tag) == 0 || lines.Length != 4 || lines[3] != "" || lines[0] != "# " + Repository + " " + tag
            || !Regex.IsMatch(lines[1], @"^[a-f0-9]{64}  litectl-linux-x64\z")
            || !Regex.IsMatch(lines[2], @"^[a-f0-9]{64}  litectl-linux-arm64\z"))
            throw new ConfigurationError("Signed manifest has an invalid revision or asset list.");
        return asset switch
        {
            "litectl-linux-x64" => lines[1][..64],
            "litectl-linux-arm64" => lines[2][..64],
            _ => throw new ConfigurationError("Unknown release asset.")
        };
    }

    private async Task Download(Uri uri, Stream output, int limit, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(limit == BinaryLimit ? 300 : 20));
        try
        {
            for (int hop = 0; hop < 5; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("litectl/" + Program.Revision);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var next = new Uri(uri, location);
                    if (uri.Host == "api.github.com" || !AssetHosts.Contains(next.Host) || next.Scheme != "https"
                        || !next.IsDefaultPort || next.UserInfo.Length != 0) throw new ConfigurationError("Unexpected release redirect.");
                    uri = next;
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK) throw new ApiError("GitHub release lookup", response.StatusCode);
                if (response.Content.Headers.ContentLength > limit) throw new ConfigurationError("Release response too large.");
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                byte[] chunk = new byte[65536];
                int length;
                while ((length = await body.ReadAsync(chunk, timeout.Token)) > 0)
                {
                    if (output.Length + length > limit) throw new ConfigurationError("Release response too large.");
                    await output.WriteAsync(chunk.AsMemory(0, length), timeout.Token);
                }
                return;
            }
            throw new ConfigurationError("Too many GitHub redirects.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ApiError("GitHub request", reason: "timed out"); }
        catch (HttpRequestException) { throw new ApiError("GitHub request"); }
    }

    public async Task Stage(string tag, string folder, string pin, CancellationToken token)
    {
        if (Number(tag) == 0) throw new ConfigurationError("Invalid revision.");
        string asset = ArchitectureName();
        async Task<string> Get(string name, int limit)
        {
            var path = Path.Combine(folder, name);
            var uri = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{name}");
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await Download(uri, target, limit, token);
            return path;
        }
        var manifest = await Get("SHA256SUMS", 4096);
        var signature = await Get("SHA256SUMS.sig", 4096);
        var digest = VerifyManifest(File.ReadAllBytes(manifest), File.ReadAllBytes(signature), pin, tag, asset);
        var binary = await Get(asset, BinaryLimit);
        await using (var file = File.OpenRead(binary))
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token)) != digest)
                throw new ConfigurationError("Release binary checksum mismatch.");
        if (!OperatingSystem.IsLinux()) throw new ConfigurationError("Linux required.");
        File.SetUnixFileMode(binary, Disk.Private | UnixFileMode.UserExecute);
        using var check = new Process
        {
            StartInfo = new(binary, "--version") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }
        };
        check.Start();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var version = check.StandardOutput.ReadToEndAsync(deadline.Token);
            await check.WaitForExitAsync(deadline.Token);
            if (check.ExitCode != 0 || (await version).Trim() != tag) throw new ConfigurationError("Staged binary revision mismatch.");
        }
        finally { if (!check.HasExited) check.Kill(); }
    }

    public async Task<int> Update(bool check, string? requested, TextWriter output, CancellationToken token)
    {
        if (check && requested != null) throw new ConfigurationError("Use either --check or --revision.");
        var latest = await Find(requested, token);
        if (latest == null)
        {
            output.WriteLine("No stable release is available.");
            return 0;
        }
        bool downgrade = Number(latest) < Number(current);
        if (latest == current || downgrade && requested == null)
        {
            output.WriteLine($"Current {current} · no update required.");
            return 0;
        }
        output.WriteLine($"Current {current} · available {latest}");
        if (check) return 0;
        if (Environment.ProcessPath != "/opt/litectl/litectl")
            throw new ConfigurationError("Run update from the protected /opt/litectl installation.");
        if (downgrade)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected) throw new ConfigurationError("Downgrading requires an interactive terminal.");
            output.Write($"Downgrading may require an older state backup. Type {latest} to confirm: ");
            if (Console.ReadLine() != latest) throw new ConfigurationError("Downgrade cancelled.");
        }

        var script = Installer();
        var pin = Pin(script);
        var temp = Directory.CreateTempSubdirectory("litectl-");
        try
        {
            await Stage(latest, temp.FullName, pin, token);
            token.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo("/bin/bash")
            {
                UseShellExecute = false,
                ArgumentList = { "-c", script, "litectl-install", "--from", temp.FullName, "--revision", latest }
            };
            if (downgrade) { info.ArgumentList.Add("--confirmed-from"); info.ArgumentList.Add(current); }
            using var install = Process.Start(info)!;
            // Once activation begins the installer owns rollback and must be allowed to finish.
            await install.WaitForExitAsync(CancellationToken.None);
            if (install.ExitCode != 0) throw new ConfigurationError("Installation failed. Check the installer diagnostics.");
            return 0;
        }
        finally { temp.Delete(recursive: true); }
    }
}
