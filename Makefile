DOCS = dotnet test tests/Litectl.Tests.csproj --no-restore --filter FullyQualifiedName=Litectl.Tests.ReferenceTests.ReferenceFiles
.DEFAULT_GOAL := build
.PHONY: help build test check docs docs-check publish

help:
	@printf '%s\n' 'Usage: make [target]' '' \
	  '  help        Show this list' \
	  '  build       Restore dependencies and build the solution (default)' \
	  '  check       Run tests, docs, links, shell and terminal checks' \
	  '  test        Build and run the offline test suite' \
	  '  docs        Regenerate references and examples after restore' \
	  '  docs-check  Check generated files without rewriting them after restore' \
	  '  publish     Publish a public GitHub release (maintainers only)' '' \
	  'See docs/DEVELOPMENT.md for prerequisites and release checks.'

build:
	dotnet build Litectl.slnx

test:
	dotnet test Litectl.slnx

check: test
	$(DOCS) -e LITECTL_DOCS=check
	python3 tools/check-links.py
	for file in install.sh tools/*.sh tests/*.sh; do bash -n "$$file" || exit 1; done
	python3 tests/terminal_smoke.py src/bin/Debug/net10.0/litectl

docs:
	$(DOCS) -e LITECTL_DOCS=write

docs-check:
	$(DOCS) -e LITECTL_DOCS=check

publish:
	./tools/publish.sh
