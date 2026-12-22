# Building and releasing litectl

Use Linux, Git and the .NET 10 SDK. Run `make` to build the solution and `make help` to list the available targets. Ordinary builds and tests require no gateway credentials or Docker. Restore downloads the pinned packages. After restore the test and reference commands work offline.

```sh
dotnet restore Litectl.slnx
dotnet build Litectl.slnx --no-restore
dotnet test Litectl.slnx --no-restore
dotnet run --project src/Litectl.csproj --no-build -- --help
```

The single executable project lives under `src/`. `tests/` contains xUnit, a fake LiteLLM gateway and sanitized fixtures. Run the optional pseudo-terminal test against an unconfigured build with Python 3.

```sh
python3 tests/terminal_smoke.py src/bin/Debug/net10.0/litectl
```

## Generated references

Generate with `make docs` or run the native command below.

```sh
dotnet test tests/Litectl.Tests.csproj --no-restore --filter FullyQualifiedName=Litectl.Tests.ReferenceTests.ReferenceFiles -e LITECTL_DOCS=write
```

Check without rewriting with `make docs-check` or its native equivalent.

```sh
dotnet test tests/Litectl.Tests.csproj --no-restore --filter FullyQualifiedName=Litectl.Tests.ReferenceTests.ReferenceFiles -e LITECTL_DOCS=check
```

The test discovers commands from the CLI tree. Defaults and comments come from `Settings.Definitions`. The provider loader, allowlist and schema exporter supply JSON Schema, the reference and unresolved examples. Run the checks before committing changes. The example credentials are environment references.

## Standalone development builds

Cross-publish with the corresponding runtime packs. On the target use glibc Linux with the .NET 10 native prerequisites including ICU, OpenSSL, zlib and libstdc++. A writable home is needed for the single-file runtime's extraction cache. No target SDK or managed runtime installation is required. Alpine/musl and other architectures are outside this release.

```sh
dotnet publish src/Litectl.csproj -c Release -r linux-x64 --self-contained true -o artifacts/x64
dotnet publish src/Litectl.csproj -c Release -r linux-arm64 --self-contained true -o artifacts/arm64
artifacts/x64/litectl --version
```

For a local review, copy the matching executable into a private, writable folder as `litectl`. Run it there and keep runtime files outside source control. The build reports `dev` until the release process supplies a revision.

## Distribution

The installer and executable pin the release public key. Keep the matching signing key in `~/.config/litectl/release.pem` with mode 0600, outside the checkout. Back it up securely. Do not generate a replacement for routine releases.

Use `tools/pin-key.sh /path/to/release.pub` only when deliberately provisioning a new public key in `install.sh`. The application embeds that exact installer. An existing key can be used through the `LITECTL_SIGNING_KEY` path. Changing the pin requires planning a trust transition for already-installed binaries. Never put a private key into a release, commit or build log.

The [GitHub releases API](https://docs.github.com/en/rest/releases/releases#list-releases) supplies published revisions. The installer and updater compare `rN` numerically and exclude drafts and prereleases by default. Use `--revision rN` to choose a published tag explicitly. An installed newer stable version never downgrades implicitly. The updater requires interactive confirmation before downgrading.

**Publication is an explicit operator action.** With a clean, already pushed commit, verified CI, both architectures smoke-tested and an authenticated GitHub CLI with release rights, run `make publish`. Use `tools/publish.sh --prerelease` for a deliberately public test release. The operator script examines releases and tags, reserves the next integer through GitHub's [create-reference API](https://docs.github.com/en/rest/git/refs#create-a-reference), builds both executable assets, signs the revision-bound SHA-256 manifest, uploads a draft, compares the downloaded assets and publishes. A competing reservation fails. Investigate failed drafts and retain reserved tags to prevent reuse. Never invoke this workflow as part of routine tests.

Release assets are `litectl-linux-x64`, `litectl-linux-arm64`, `SHA256SUMS` and `SHA256SUMS.sig`. [OpenSSL](https://docs.openssl.org/3.5/man1/openssl-dgst/) produces the detached RSA-SHA256 signature. The executable checks it using [.NET RSA verification](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rsa.verifydata?view=net-10.0). Both paths verify the exact architecture digest, revision and staged executable.

## Bootstrap after publication

Debian 13 users can install the prerequisites with `sudo apt install bash curl ca-certificates python3 openssl coreutils util-linux sudo libicu76 libstdc++6 zlib1g`.

The bootstrap depends on Bash, curl, Python 3 for release listing, OpenSSL, coreutils, util-linux and sudo for protected placement. Inspect `install.sh` and verify its pin against a trusted copy first. Running a script from a moving branch trusts that branch and GitHub transport. A checksum signature covers the release artifacts only. Use the following steps to inspect the script before running it.

```sh
curl -fsSLo install.sh https://raw.githubusercontent.com/bobapplemac/litectl/main/install.sh
less install.sh
bash install.sh
litectl
litectl update --check
```

Start as the intended runtime account. A root operator can specify `--user USER`. For a trusted offline bundle pass `--from /absolute/path --revision rN` with the matching signed assets. The protected install rejects unrelated paths and symlinks. Updates are staged on the same filesystem and preserve settings, data and a previous binary. Failed installed-version validation restores the previous binary. After a successful update restart old consoles. Before an intentional downgrade back up state and check compatibility.

### Disposable installation checks

Run `tests/prepare-installation.sh /path/to/new-directory` from a committed checkout. It exports HEAD, signs local positive and negative test bundles under a disposable key in a temporary copy, and discards the private key. It needs the .NET runtime packs for both Linux architectures. Never use these bundles for publication.

Use **only a disposable Linux guest** with a fresh filesystem, a non-root `review` account and the installation prerequisites. Mount or copy the output subdirectory for the guest architecture (`x64` or `arm64`) to `/bundle`. Run `bash /bundle/scenario` as root in that guest. This runs [the installation smoke test](../tests/installation-smoke.sh) against the guest's actual `/opt` and `/usr/local/bin`. It checks invalid signatures, failed first installs and retries, permission boundaries, an upgrade, reinstall, downgrade refusal, post-activation rollback and preserved data. Discard the guest and bundles after testing. See [the compatibility report](COMPATIBILITY.md) for the environments tested.

After publishing a stable release, run the **Check public installer** workflow on main. It downloads the public script and compares it with the checked-out installer before running it on fresh GitHub-hosted x64 and ARM64 runners. It checks the runtime account, installed revision and updater. This manual workflow never publishes a release.
