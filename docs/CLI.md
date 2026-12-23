# Command line

Generated from the application help. Run `make docs` to refresh.

## litectl

```text
Description:
  Browse models and manage selected LiteLLM deployments. Run with no arguments for the console.

Usage:
  litectl [command] [options]

Options:
  --config <config>  Use this settings.toml file.
  -?, -h, --help     Show help and usage information
  --version          Show version information

Commands:
  sync            Refresh supported deployments except those excluded from sync.
  status          Read local state and cache freshness without contacting the gateway.
  doctor          Run read-only configuration, installation and LiteLLM checks.
  backup <file>   Export a private JSON profile including any literal management key.
  restore <file>  Preview and confirm replacing the local profile from a trusted JSON backup.
  update          Install a GitHub release for this architecture.
```

## litectl sync

```text
Description:
  Refresh supported deployments except those excluded from sync.

Usage:
  litectl sync [options]

Options:
  --json             Emit one JSON result on standard output.
  --dry-run          Preview live changes without writing anything.
  -?, -h, --help     Show help and usage information
  --config <config>  Use this settings.toml file.
```

## litectl status

```text
Description:
  Read local state and cache freshness without contacting the gateway.

Usage:
  litectl status [options]

Options:
  --json             Emit one JSON result on standard output.
  -?, -h, --help     Show help and usage information
  --config <config>  Use this settings.toml file.
```

## litectl doctor

```text
Description:
  Run read-only configuration, installation and LiteLLM checks.

Usage:
  litectl doctor [options]

Options:
  --json             Emit one JSON result on standard output.
  -?, -h, --help     Show help and usage information
  --config <config>  Use this settings.toml file.
```

## litectl backup

```text
Description:
  Export a private JSON profile including any literal management key.

Usage:
  litectl backup <file> [options]

Arguments:
  <file>  New .json file in a secure location.

Options:
  -?, -h, --help     Show help and usage information
  --config <config>  Use this settings.toml file.
```

## litectl restore

```text
Description:
  Preview and confirm replacing the local profile from a trusted JSON backup.

Usage:
  litectl restore <file> [options]

Arguments:
  <file>  Private backup file (0600).

Options:
  --dry-run          Validate and preview without restoring.
  -?, -h, --help     Show help and usage information
  --config <config>  Use this settings.toml file.
```

## litectl update

```text
Description:
  Install a GitHub release for this architecture.

Usage:
  litectl update [options]

Options:
  --check                Report the highest stable revision without installing.
  --revision <revision>  Select an existing published revision, such as r42.
  -?, -h, --help         Show help and usage information
  --config <config>      Use this settings.toml file.
```
