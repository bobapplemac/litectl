DOCS = dotnet test tests/Litectl.Tests.csproj --no-restore --filter FullyQualifiedName=Litectl.Tests.ReferenceTests.ReferenceFiles
.DEFAULT_GOAL := build
.PHONY: help build test docs docs-check publish

help:
	@printf '%s\n' 'Usage: make [target]' '' \
	  '  help        Show this list' \
	  '  build       Restore dependencies and build the solution (default)' \
	  '  test        Build and run the offline test suite' \
	  '  docs        Regenerate references and examples after restore' \
	  '  docs-check  Check generated files without rewriting them after restore' \
	  '  publish     Sign and publish a public GitHub release (maintainers only)' '' \
	  'See docs/DEVELOPMENT.md for prerequisites and release checks.'

build:
	dotnet build Litectl.slnx

test:
	dotnet test Litectl.slnx

docs:
	$(DOCS) -e LITECTL_DOCS=write

docs-check:
	$(DOCS) -e LITECTL_DOCS=check

publish:
	./tools/publish.sh
