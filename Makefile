DOCS = dotnet test tests/Litectl.Tests.csproj --no-restore --filter FullyQualifiedName=Litectl.Tests.ReferenceTests.ReferenceFiles
.PHONY: build test docs docs-check

build:
	dotnet build Litectl.slnx

test:
	dotnet test Litectl.slnx

docs:
	$(DOCS) -e LITECTL_DOCS=write

docs-check:
	$(DOCS) -e LITECTL_DOCS=check

.PHONY: publish
publish:
	./tools/publish.sh
