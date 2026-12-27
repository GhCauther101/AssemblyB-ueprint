# Assembly Blueprint

An Avalonia desktop app that reads .NET assemblies and draws them as blocks, call stacks and memory maps.
It reads metadata and IL only. It does not load or execute the code, and it does not run MSBuild.

## Run

Requires the .NET 10 SDK and access to NuGet (for Avalonia).

```
dotnet build AssemblyBlueprint.slnx
dotnet run --project src/Blueprint.App
dotnet run --project src/Blueprint.App -- path/to/YourApp.sln
dotnet run --project tests/Blueprint.Tests          # core checks
```

Build the project you want to inspect first. For `.csproj`, `.sln` and `.slnx` the app opens the
newest matching output under `bin/` or `artifacts/bin/`.

## Tabs

| Tab | Shows |
| --- | --- |
| Explorer | Assembly, class, method and member tree |
| Classes, Methods, Members, Enums | Square blocks, grouped two levels deep |
| Call Stack | Paths that reach the selected method, with passed arguments and locals; or a pasted stack trace |
| Memory | Class layout, static storage, or a method's logical stack frame |

The right pane shows details and IL for the selected item.

## Limits

- **Call stacks are static.** They show paths present in the code, not what one run did, and there are no
  runtime values. Reflection, dependency injection, events raised by frameworks and calls through delegate
  variables are not followed. At most 20 paths, 25 frames deep, are shown.
- **Argument expressions** come from a single pass over the IL. A value that depends on a branch shows as `?`.
- **Memory maps are estimates** for x64. The CLR can reorder fields and the JIT can keep values in registers.
  Structs from assemblies that are not loaded are marked approximate.
- **Local names and line numbers** need a portable or embedded PDB.
- Only the projects you open are loaded, not their NuGet dependencies.
- Multi-targeted projects: the most recently written output wins.

## Layout

```
src/Blueprint.Core   loading, IL analysis, call graph, memory layout, grouping (no NuGet packages)
src/Blueprint.App    Avalonia UI
samples/SampleApp    small program used by the tests
tests/Blueprint.Tests
```
