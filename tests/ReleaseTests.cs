using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Litectl.Tests;

public class ReleaseTests : Temporary
{
    [Fact]
    public async Task StableSelectionIsNumericAndPaged()
    {
        using var gateway = new FakeGateway
        {
            Instead = request =>
            {
                Assert.Null(request.Headers.Authorization);
                return request.RequestUri!.Query.EndsWith("page=1")
                    ? FakeGateway.Json(Enumerable.Range(0, 100).Select(_ => new { tag_name = "r9", draft = false, prerelease = false }))
                    : FakeGateway.Json(new[]
                    {
                        new { tag_name = "r10", draft = false, prerelease = false },
                        new { tag_name = "r11", draft = false, prerelease = true },
                        new { tag_name = "r12", draft = true, prerelease = false },
                        new { tag_name = "v1000", draft = false, prerelease = false }
                    });
            }
        };
        using var client = ModelApi.OpenClient(gateway);
        var releases = new Releases(client, "r9");
        Assert.Equal("r10", await releases.Find(null, default));
        Assert.Equal("r11", await releases.Find("r11", default));
        await Assert.ThrowsAsync<ConfigurationError>(() => releases.Find("r12", default));
        await Assert.ThrowsAsync<ConfigurationError>(() => releases.Find("r01", default));
        using var output = new StringWriter();
        Assert.Equal(0, await new Releases(client, "r20").Update(false, null, output, default));
        Assert.Contains("no update", output.ToString());
        Assert.All(gateway.Calls, command => Assert.StartsWith("GET /repos/bobapplemac/litectl/releases?", command));
    }

    [Theory]
    [InlineData("good")]
    [InlineData("checksum")]
    [InlineData("signature")]
    [InlineData("tag")]
    [InlineData("version")]
    [InlineData("incomplete")]
    public async Task ValidateBeforeActivation(string scenario)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var key = RSA.Create(2048);
        var tag = scenario == "tag" ? "r9" : "r10";
        string version = scenario == "version" ? "r11" : "r10";
        var script = Encoding.ASCII.GetBytes($"#!/bin/sh\necho {version}\n");
        var hash = Convert.ToHexStringLower(SHA256.HashData(script));
        var manifest = Encoding.ASCII.GetBytes($"# bobapplemac/litectl {tag}\n{hash}  litectl-linux-x64\n{hash}  litectl-linux-arm64\n");
        var signature = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (scenario == "signature") signature[0] ^= 1;
        using var gateway = new FakeGateway
        {
            Instead = request =>
            {
                Assert.Null(request.Headers.Authorization);
                Assert.StartsWith("https://github.com/bobapplemac/litectl/releases/download/r10/", request.RequestUri!.AbsoluteUri);
                var content = request.RequestUri.Segments.Last() switch
                {
                    "SHA256SUMS" => manifest,
                    "SHA256SUMS.sig" => signature,
                    _ => scenario == "checksum" ? "bad"u8.ToArray() : script
                };
                return new HttpResponseMessage(scenario == "incomplete" ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                    { Content = new ByteArrayContent(content) };
            }
        };
        using var client = ModelApi.OpenClient(gateway);
        var update = new Releases(client, "r9");
        Task Stage() => update.Stage("r10", Folder, key.ExportSubjectPublicKeyInfoPem(), default);
        if (scenario == "good") await Stage();
        else if (scenario == "incomplete") await Assert.ThrowsAsync<ApiError>(Stage);
        else await Assert.ThrowsAsync<ConfigurationError>(Stage);
    }
}
