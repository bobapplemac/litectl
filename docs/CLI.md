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
  sync    Refresh metadata and evaluate availability for all managed deployments.
  status  Read local state and cache freshness without contacting the gateway.
  doctor  Run read-only configuration, installation and LiteLLM checks.
  update  Install a signed GitHub release for this architecture.
```

## litectl sync

```text
Description:
  Refresh metadata and evaluate availability for all managed deployments.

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

## litectl update

```text
Description:
  Install a signed GitHub release for this architecture.

Usage:
  litectl update [options]

Options:
  --check                Report the highest stable revision without installing.
  --revision <revision>  Select an existing published revision, such as r42.
  -?, -h, --help         Show help and usage information
  --config <config>      Use this settings.toml file.
```
