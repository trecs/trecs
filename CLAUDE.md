## Build

**Main project (Unity):**
Open `UnityProject/Trecs/Trecs.sln` in Unity 6000.3.10f1+ or your IDE.

**Source generator:**
```bash
dotnet build SourceGen/Trecs.SourceGen/Trecs.SourceGen.sln -c Release
```

To rebuild and install the source generator DLL into the Unity project:
```bash
cd SourceGen/Trecs.SourceGen && ./build_and_install.sh
```

## Tests

Run Unity tests in the Test Runner (**Window > General > Test Runner**) for **EditMode** (`Assets/Trecs.Tests/`) and **PlayMode** (`Assets/Trecs.Tests.PlayMode/`).

Run source generator tests with:
```bash
dotnet test SourceGen/Trecs.SourceGen/Trecs.SourceGen.sln
```

A cold `Unity.exe -batchmode -runTests` run takes several minutes for startup, compilation, and domain reload. Make all edits first. Pass `-testFilter` with only the changed test methods or the single fixture that the change touches.

## Code Style

Uses [CSharpier](https://csharpier.com/) for formatting:
```bash
cd UnityProject/Trecs && dotnet tool restore && dotnet csharpier format ./Assets
```

## Project Structure

- `UnityProject/Trecs/Assets/com.trecs.core/` - Core ECS library
- `UnityProject/Trecs/Assets/Trecs.Tests/` - EditMode unit tests (editor-only)
- `UnityProject/Trecs/Assets/Trecs.Tests.PlayMode/` - PlayMode and sample integration tests
- `UnityProject/Trecs/Assets/Samples/` - Sample projects
- `SourceGen/Trecs.SourceGen/` - Roslyn source generator

## Conventions

- Components are unmanaged structs implementing `IEntityComponent`
- Tags are marker structs implementing `ITag`
- Entity templates implement `ITemplate` with `ITagged<>` and field declarations
- Systems implement `ISystem` as a `partial class` or `partial struct` (with optional `[RunInBurst]`)
- Namespaces follow folder structure under `Trecs` / `Trecs.Internal`
