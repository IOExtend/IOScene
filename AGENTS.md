# AGENTS.md

## Scope and workflow

- Read [CONTRIBUTING.md](CONTRIBUTING.md), [docs/contract.md](docs/contract.md) (especially section 5), and [docs/keys.md](docs/keys.md) before changing the model. The contract is authoritative; open an issue and agree the scope before model or file-format changes.
- Keep changes focused, preserve unrelated edits, and check existing issues and pull requests before starting. Use the existing formatting conventions, nullable reference types, XML documentation for public APIs, and short English comments explaining intent.
- Develop independently under the clean-room policy. Do not add vendor/decompiled/leaked source, proprietary SDKs or files, customer models, private sample metadata, or personal data. Use synthetic scenes and committed public golden files. Follow [SECURITY.md](SECURITY.md) for private reporting of security issues.

## Repository boundaries

- `src/IOScene`: dependency-free managed scene model, structural validation and JSON serialization. It represents tessellated data, not a source-format authoring model. All geometry is in metres, right-handed, Z up, with one coordinate space per document.
- `src/IOScene.Formats` and `src/IOCoord`: optional preview tools consuming the public IOScene API; keep tool-specific behavior out of the core.
- `tests/IOScene.Tests` and `tests/IOScene.Tools.Tests`: core and tools tests. `tests/golden` holds immutable compatibility fixtures.

## Compatibility

- Patch releases in the 0.x line may add compatible features or fix defects. Consumers must be able to ignore new optional members and new values of open enums while still producing correct results for the scenes they already handle. Do not change existing meanings, units, defaults, positional record parameters, public members or enum ordering. Omit new optional members or lists from JSON when null or empty, as specified by the contract. Never regenerate existing golden files to make tests pass.
- Update contract documentation, key registry where applicable, public XML documentation and tests together. Changes that cannot be ignored correctly are breaking changes and need a coordinated minor-version plan across dependent adapters and consumers.
- Keep the package-validation baseline intact. Check package compatibility with `dotnet pack`. For unreleased cross-repo work use a local package feed as described in CONTRIBUTING.md; do not commit machine-specific NuGet configuration.

## Build and verification

Use the SDK in `global.json` and both .NET 8/10 runtimes. From the repository root:

```sh
dotnet restore IOScene.slnx
dotnet build IOScene.slnx -c Release --no-restore
dotnet test IOScene.slnx -c Release --no-build
dotnet test IOScene.slnx -c Release -p:DynamicCodeSupport=false
dotnet pack IOScene.slnx -c Release -o artifacts
```

- Add focused regression tests for behavior changes, including validation and round-trip cases as relevant. Warnings are errors; the library must not read the environment or write to the console.
- In the PR, state the problem/change, whether any contract change is additive or breaking and why, test commands/results and any skipped checks. Do not claim tests were run if they were not. Leave merges, release tags and publishing to maintainers unless explicitly authorized.
