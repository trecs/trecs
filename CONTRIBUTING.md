# Contributing to Trecs

Thank you for your interest in contributing to Trecs! This document provides guidelines and instructions for contributing.

## Reporting Bugs

Please use the [bug report template](https://github.com/svermeulen/trecs/issues/new?template=bug_report.yml) when filing issues. Include:

- Your Unity version
- Your Trecs version
- Steps to reproduce the issue
- Expected vs actual behavior
- Any relevant logs or screenshots

## Suggesting Features

Use the [feature request template](https://github.com/svermeulen/trecs/issues/new?template=feature_request.yml). Describe the use case and why the feature would be valuable.

## Development Setup

### Prerequisites

- **Unity** 6000.3.10f1 or later
- **.NET SDK** 9.0 (pinned by `SourceGen/Trecs.SourceGen/global.json`) and .NET 8.0 runtime (for running source-generator tests)
- **Git**

### Getting Started

1. Fork and clone the repository:
   ```bash
   git clone https://github.com/<your-username>/trecs.git
   ```

2. Open the Unity project:
   - Open Unity Hub
   - Add the project at `UnityProject/Trecs/`
   - Open with Unity 6000.3.10f1+

3. The core library is at `Assets/com.trecs.core/`, EditMode tests are at `Assets/Trecs.Tests/`, and PlayMode tests are at `Assets/Trecs.Tests.PlayMode/`.

### Symlinks (Windows)

The repository tracks git symlinks. Without symlink support they check out as text files holding their target path, and the samples fail to compile.

Enable symlinks in your git client before cloning — this needs [Developer Mode](https://learn.microsoft.com/en-us/windows/apps/get-started/enable-your-device-for-development) or an elevated shell:
```bash
git config --global core.symlinks true
```

Alternatively, enable symlinks after cloning, then re-checkout the links. Git considers the placeholders up to date, so each one has to be deleted before it is restored:
```bash
git config core.symlinks true

rm -f UnityProject/Trecs/Assets/Samples/Core
git checkout -- UnityProject/Trecs/Assets/Samples/Core

rm -f docs/changelog.md
git checkout -- docs/changelog.md
```

### Building the Source Generator

The Roslyn source generator is a separate .NET project:

```bash
cd SourceGen/Trecs.SourceGen
dotnet build -c Release
```

To install the built DLL into the Unity project:

```bash
cd SourceGen/Trecs.SourceGen
./build_and_install.sh
```

CI verifies that the committed `Trecs.SourceGen.dll` matches a fresh Release build (via `ilspycmd` diff), so always re-run `./build_and_install.sh` after changing the generator.

### Running Tests

Run Unity tests via **Window > General > Test Runner** in both **EditMode** (`Assets/Trecs.Tests/`) and **PlayMode** (`Assets/Trecs.Tests.PlayMode/`).

Run Roslyn source-generator unit tests with:

```bash
dotnet test SourceGen/Trecs.SourceGen/Trecs.SourceGen.sln
```

### Code Style

This project uses [CSharpier](https://csharpier.com/) for code formatting. To format your code:

```bash
cd UnityProject/Trecs
dotnet tool restore
dotnet csharpier format ./Assets
```

To check formatting without modifying files:

```bash
dotnet csharpier check ./Assets
```

You can also run `./scripts/format_csharp.sh` to format both the Unity assets and the source generator project.

### Documentation

The docs site is built with [MkDocs](https://www.mkdocs.org/) (Material theme). To preview locally:

```bash
pip install mkdocs mkdocs-material
mkdocs serve
```

`mkdocs build --strict` runs in CI and must pass before merging — broken cross-references and dangling anchors will fail the build.

### Source Generator Diagnostics

The Roslyn generator emits structured diagnostics in the `TRECS001`–`TRECS135` range (plus `TRECS996` and `TRECS999`). Each diagnostic has a dedicated test under `SourceGen/Trecs.SourceGen/Trecs.SourceGen.Tests/` — when you add or retire a diagnostic, add a matching test and update `AnalyzerReleases.Unshipped.md`.

## Pull Request Process

1. Create a feature branch from `main`
2. Make your changes
3. Ensure EditMode, PlayMode, and source-generator tests pass
4. Run the code formatter (`./scripts/format_csharp.sh`)
5. Submit a pull request with a clear description of the changes

## Release Checklist

When cutting a new release (e.g. `0.4.0`):

1. Bump `"version"` in `UnityProject/Trecs/Assets/com.trecs.core/package.json`.
2. Bump `<Version>` in `SourceGen/Trecs.SourceGen/Trecs.SourceGen/Trecs.SourceGen.csproj`, run `SourceGen/Trecs.SourceGen/build_and_install.sh`, and commit the updated `Trecs.SourceGen.dll`.
3. Roll entries from `SourceGen/Trecs.SourceGen/Trecs.SourceGen/AnalyzerReleases.Unshipped.md` into `AnalyzerReleases.Shipped.md` under `## Release X.Y.Z`.
4. Stamp `## [Unreleased]` in `CHANGELOG.md` as `## [X.Y.Z] - YYYY-MM-DD` and add a fresh `## [Unreleased]` header above it.
5. Update the OpenUPM version snippet in `README.md` and `docs/getting-started.md`.
6. Run `mkdocs build --strict`, `./scripts/spellcheck_docs.sh`, `dotnet test SourceGen/Trecs.SourceGen/Trecs.SourceGen.sln`, and the Unity EditMode/PlayMode test suites.
7. Tag `core/vX.Y.Z` and push.

### PR Guidelines

- Keep PRs focused on a single change
- Include tests for new functionality
- Update documentation if you change public APIs
- Follow existing code conventions

## License

By contributing to Trecs, you agree that your contributions will be licensed under the [MIT License](LICENSE).
