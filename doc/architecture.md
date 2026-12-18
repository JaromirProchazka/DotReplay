# Architecture

## Overview

DotReplay is a modular monolith: one CLI program built from modules with explicit, tested boundaries. It consists of a Back-end API, a controller, stages, a model and shared modules:

- **Back-end API (public interface).** The `dotreplay` CLI with its commands, options, exit codes and error codes, and the versioned file formats of the Session directory (R9, R26, R28). Users and other programs use DotReplay only through it. Nothing inside DotReplay depends on any particular client. The file formats and the commands `record`, `run-tests` and `describe-target` follow version 1 of the shared [Auto Debugger contract](https://github.com/norilanda/debug-infra-gentests/tree/develop/vs-code-extension/contract), as of upstream commit `e85ddcd` (2026-12-13): `run.json`, `trace.json`, `tests.json`, `results.json`, `request.json` and the output of `describe-target`. That version records several Target methods per run (`targets[]`), an optional thread table (`threads[]`) and a `timeout` test result. DotReplay adds what the contract allows: its own `manifest.json`, the backend-private `.dotreplay/` folder, a `typeArguments` key on the calls of generic Target methods and of Target methods of generic types in `trace.json`, and, for the concurrency Strategies (O1), a `findings` key in `trace.json`. As the contract describes, `Core` writes each file of the Session directory, e.g. `run.json`, under a temporary name, `<file>.tmp` in the file's folder, and then renames it; the folders, e.g. the test project and the recording, are written in place (see Atomic writes under [Core](#core) Output).
  - `dotreplay [options]`: the full run ([pipeline_run.md](use-cases/pipeline_run.md), R6).
  - `dotreplay record --request <file> --run-dir <dir>`: the full run as the contract's `record` command, which takes its inputs from a Record request.
  - `dotreplay analyze [options]`: the analysis stage.
  - `dotreplay generate-tests --run-dir <dir> [options]`: the test generation stage.
  - `dotreplay run-tests --run-dir <dir> [--test <testId>]… [--test-timeout <s>]`: the test running stage, as the contract defines it; `--test-timeout` is an optional DotReplay addition.
  - `dotreplay describe-target --file <file> --line <n> [--config <file> --configuration <name>] [--workspace-folder <dir>]`: describes the method at a line of a source file for a front end, as the contract defines it: a Target description, or the contract's error document ([target_description.md](use-cases/target_description.md)).
  - `dotreplay --help`: prints the usage.
- **Controller.** Part of the `Cli` host module. Each stage command names one stage, and the controller calls that stage and nothing else. Around that call it parses the configuration, keeps secrets in memory, maps failures to error codes and writes the Manifest. It never decides which stage runs next. That decision belongs to whoever calls the CLI. The one exception is the full run, also in the form of the contract's `record` command: it calls the three stages in a fixed order and stops after the first `FAILED` stage or a cancelled (`CANCELLED`) test generation or test running; after a cancelled analysis it goes on with the calls recorded so far, e.g. of a long-running Target application. It decides whether to run the next stage only from the stage reports, never from the content of a stage's output. At the end it writes a next-step hint for the User to the Manifest and to the standard output. The full run with this hint is the mode that R6 asks for. The `describe-target` command calls no stage and writes no Manifest: the controller gets the answer, a Target description or the contract's error document, from `Instrumentation` and prints it.
- **Stages.** Analysis, test generation and test running, one for each use case. Each stage is a separate module. Stages do not know about each other. Each reads its input from the model and writes its output to the model (R10, R11, R23).
- **Model.** The Session directory, which is the file part of the Back-end API.
- **Shared modules.** They are not stages, so using them does not break R23.
  - `Core`: the data formats of the Session directory (models of its files, value model, readers and writers), the stage interface, i.e. the common types the stages exchange with the controller, with its error codes, the interfaces of `Instrumentation` with their types, the models of the output of `describe-target`, `MethodSignature` and `TypeName`, and the Strategy API, versioned by the major version of the `Core` assembly. It is used by all modules.
  - `Instrumentation`: the Mono.Cecil weaver, the Recorder, a process runner with timeouts, and `TargetDescriber`, which reads the source with Roslyn for `describe-target`. Only the `Cli`, the composition root, references it (see [Structure](#structure)). The `Cli` passes it on through `Core` interfaces: to the analysis stage, and through it to the Strategy, as `IInstrumentation`; to the test running stage only its process runner, as `IProcessRunner`, because the contract's `run-tests` must not need the instrumentation used for recording. For `describe-target`, the `Cli` uses only its `TargetDescriber`, as `ITargetDescriber`, which needs neither the weaver nor the Recorder, as the contract requires.

The analysis stage runs exactly one Strategy per run (R24, R25). A command-line flag or the Run configuration selects it:

- `record` is the default and the only Strategy in the main goals.
- `interleaving`, `fuzzing` and `sharpdetect` are optional Strategies (O1).
- A custom Strategy can be loaded from a user assembly.

The analysis stage writes the result of every Strategy as the Analysis output file (the contract's `trace.json`), in the common format, as R24 requires, so test generation works with the output of any Strategy. Strategies are never combined in one run, so their interactions never need to be handled.

### Context

```mermaid
flowchart LR
  DEV["User: C#/.NET developer"] -- "CLI commands" --> SYS
  CLIENT["Any Back-end API client, e.g. a GUI (outside this project)"] -. "CLI commands, reads session files and the output of describe-target" .-> SYS
  subgraph SYS["DotReplay"]
    CLI["dotreplay CLI"]
    MODEL[("Session directory")]
  end
  CLI -- "instruments and runs" --> APP["Target application (.NET 8, x64, Windows)"]
  CLI -- "generates and runs" --> TESTS["Generated xUnit tests"]
```

DotReplay is used mainly from the command line, or through an independent front end. Both communicate with the System the same way: they give commands through the CLI and read the results from the JSON files in the Session directory or, for `describe-target`, from its standard output, which follow the documented Back-end API. On command, the System runs the Target application with instrumentation, generates a Test suite, and runs it.

### Structure

```mermaid
flowchart TB
  CLI["Cli (host, controller)"]
  subgraph Stages["Stage modules"]
    AN["Analysis"]
    GEN["Generation"]
    RUN["Running"]
  end
  CUSTOM["Custom Strategy (user assembly)"]
  GENS["Test generators (swappable)"]
  INS["Instrumentation (not a stage)"]
  CORE["Core (shared kernel)"]
  MODEL[("Session directory")]
  CLI --> AN
  CUSTOM --> CORE
  CLI --> GEN
  CLI --> RUN
  CLI -- "constructs" --> INS
  CLI --> CORE
  AN -. "loads one Strategy" .-> CUSTOM
  GEN -. "selects one generator" .-> GENS
  Stages --> CORE
  INS --> CORE
  CORE --> MODEL
```

The System is a modular monolith with a dispatching controller. The controller, in the `Cli` module, calls the stage modules (analysis, test generation, test running), which are mutually decoupled: no stage module references another. The stages write their outputs as JSON files in the Session directory (the model) through the `Core` writers. Any Back-end API client can use these outputs. The analysis stage runs one swappable Strategy, selected by the Run configuration or a command-line flag. The Analysis module creates the built-in Strategy or loads the custom one. Solid arrows are compile-time dependencies, and dotted arrows are run-time choices: loading a custom Strategy and selecting a built-in test generator.

`Cli` depends on `Instrumentation` only as the composition root: it constructs one `TargetProcessRunner` and, when the analysis runs, one `InstrumentationService` on top of it, and passes them to the stages as `IProcessRunner` and `IInstrumentation` of `Core` (see [Controller](#controller)). For `describe-target`, it constructs a `TargetDescriber` and calls it as `ITargetDescriber` of `Core`. The analysis stage passes its `IInstrumentation` on to the Strategy in `AnalysisContext`. So no stage and no Strategy references `Instrumentation`, and all of them use the same instances.

The **test generation stage has swappable test generators**. They are built into the Generation module behind one interface. The Run configuration or a command-line flag selects one generator per run, as it selects the Strategy in analysis. The default generator is Exhaustive combinatorial testing (R31, could R32). The temporal trace-based and LLM-based generators of the Java Auto-debugger can be added as future work. A concurrency generator produces tests from the Findings of the concurrency Strategies (R8, R30, O1). It runs in addition to the selected generator whenever the Analysis output file contains Findings. The contract lists each call in the `callIndices` of at most one test, so the test of a Finding lists the calls of that Finding, and the tests of the selected generator leave those calls out; a test left with no calls has `callIndices: []`. Unlike Strategies, generators are not loaded from user assemblies: the result of every Strategy is written in the common format (R24), so the built-in generators can read the output of any Strategy, including a custom one.

### Swappable strategies

The default **record Strategy** simply records the calls of the Target methods, as the Java Auto-debugger does. It runs the instrumented Target application once and does not steer it, unlike the interleaving and fuzzing Strategies; the effects of the instrumentation itself are listed in the [Instrumentation](#limitations-and-open-points-4) limitations. For every call of a Target method, it records the arguments and the fields bound to that Target method at the entry and at the exit, together with the outcome of the call.

A **sharpdetect Strategy** uses SharpDetect for testing concurrent applications in O1, as a swappable built-in Strategy. SharpDetect itself captures only primitive values and object IDs, not complex values, so it is used only for concurrent applications. In the M1 experiment, SharpDetect found a deadlock and a data race. Its Findings, joined with the values recorded by the Mono.Cecil recorder, were enough to generate one test per bug. Each test fails on the buggy code and passes on the fixed code. This holds under the following conditions:

- SharpDetect reports only where a bug is, so the argument values must come from the Recorder.
- The Recorder must not synchronize threads: a lock adds an ordering between the threads that can hide data races from SharpDetect. The Recorder therefore takes no lock of its own (see [Recorder runtime](#recorder-runtime)), but BCL code that it calls, e.g. to enumerate a `ConcurrentBag<T>`, may; this is to be verified in O1 (the [Instrumentation](#limitations-and-open-points-4) open point "BCL code inside the Recorder").
- SharpDetect reports only deadlocks that actually happen in the analysed run.
- Its HTML report is its only output, so the SharpDetect version is pinned.
- The generated tests reproduce a bug reliably only if DotReplay controls the thread schedule in the test. Without that, a bug is reproduced only sometimes.

## Modules

The controller calls each stage in two steps:

1. **Validate.** The stage checks its input: for analysis, the request that the controller builds from the command-line options and the Run configuration, or from the Record request; for test generation and test running, the outputs of the earlier step, read from the model through `Core`. If the input is invalid or missing, the stage writes the failure where the contract requires it (the analysis and test generation stages set the status of `run.json` to `failed`, and the test running stage writes the top-level `error` of `results.json`) and reports a documented error code (see [errors.md](errors.md)). Nothing else is run.
2. **Run.** The stage does its job and writes its result back to the model through `Core`. The controller then writes the Manifest, which marks the output as `COMPLETE`, `PARTIAL` or `FAILED`.

Test generation and test running also have `Fail`, which writes a failure as `Validate` does: the controller passes it an `INTERNAL_ERROR` in the Cli or one that escapes from the stage, and test running's `Fail` also `INVALID_ARGUMENTS` of `run-tests`. The analysis stage has none, so for it only the Manifest is written (see [Controller](#controller)).

Each stage cleans up after itself (R33):

- **Before its first write**, also before it writes a failure, the stage removes the files of an earlier run that its output replaces, each with the temporary file `<file>.tmp` that a crash can leave:
  - The analysis stage removes every file DotReplay owns in the Session directory except the Manifest: `request.json`, `run.json`, `trace.json`, `tests.json`, `results.json`, the test project in `tests/` and `.dotreplay/`. Started by the `record` command, it instead empties the Session directory except the Manifest, also of the files DotReplay does not own, and then writes `request.json`, the copy of the Record request, first, as the contract requires.
  - The test generation stage removes `tests.json`, `results.json`, both copies of the test project (`tests/` and `.dotreplay/tests/`) and `counts.tests` in `run.json`.
  - The test running stage replaces only the results of the tests it runs, or after `TEST_BUILD_FAILED` those of the selected tests, and keeps the other results, as the contract's `run-tests` requires.
- **The Manifest belongs to the controller.** Right before it calls a stage's `Validate` or `Fail`, the controller removes the Manifest entries that the stage's output replaces; a removal that fails is only a warning (see `ManifestRecorder` under [Controller](#controller)).
- **Only files DotReplay owns are removed**, except by the `record` command. Any other file in the Session directory is left alone; in `tests/`, DotReplay owns only the files of the [Generated test project](#generated-test-project). A file that cannot be removed ends the stage with `SESSION_DIRECTORY_ERROR`.
- **At its end**, also after a failure, the stage removes its working folders. A working folder that cannot be removed, e.g. because a killed process still holds a file, is reported as a warning on the standard error output and is removed at the start of the next run.

Configuration errors are found before any stage starts, so they write and remove nothing. The one exception is `INVALID_ARGUMENTS` of `run-tests` when `--run-dir` names an existing directory: as the contract requires, it is written as the top-level `error` of `results.json`, and the Manifest records the test running as `FAILED` (see [errors.md](errors.md)).

In the Components diagrams of the sections below, an arrow labelled with an interface of `Core`, e.g. `IInstrumentation`, is a call through that interface, not a reference to the module it points to.

### Analyses

The interaction with this stage is described in the `doc/use-cases/analysis.md` use-case.

> **NOTE:** This section specifies how the stage is built. It covers R1–R3, R7, R10, R12 (in part), R13, R16–R18, R21, R23–R29 and R33. The design follows the two M1 experiments in [`demo/feasibility_experiment_mono_cecil/`](../demo/feasibility_experiment_mono_cecil) and [`demo/feasibility_experiment_sharpdetect/`](../demo/feasibility_experiment_sharpdetect), and fixes the gaps they left open: a call that throws, a crash or a timeout that loses the recording, a Recorder lock that hides data races, the `deps.json` of the Target application, and generic, `async` and iterator Target methods (see [Instrumentation](#instrumentation)).

#### Inputs

Every option can be given on the command line or as a key of the Run configuration. Options on the command line override the file. The `record` command takes them from its Record request instead: the Target methods and fields from its `targets`, the other options from its `dotnet` part (see [Controller](#controller)). The keys are new for the real System. The mock follows the Java Auto-debugger CLI, which allows only one method.

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--assembly` | `assembly` | The Target application: its main `.dll`. Required. | |
| `--method` (repeatable) | `methods` | Target methods, e.g. `Com.Example.Calculator.Add(int,int)`, written as described below. At least one is required. | |
| `--fields` | `fields` | The fields to record, the variables of R1, as full names, e.g. `Com.Example.Account.balance`, separated by commas outside `<>`. | none |
| `--args` | `args` | The application arguments. They are passed to the process as an argument list and never written to a file (R18), except in the `request.json` of the `record` command (see the [Controller](#limitations-and-open-points-3) limitations). | none |
| `--source` | `source` | The source folder of the Target application. The analysis stage only passes it on, for the source references in tests (R12). | none |
| `--output-dir` | `outputDir` | The Session directory. Required. It must not be the folder of `--assembly` or lie inside it. It is not checked to be a Session directory: the analysis removes every file DotReplay owns there (see [Modules](#modules)) and writes `run.json` there, and the controller the Manifest, also when validation fails, e.g. after a typo in `--assembly`. So it removes the User's edits in `tests/`, or the `*Test.cs` files of a folder `tests/` that is not DotReplay's. It must lie outside any repository and any SDK-style project folder, the Target application's included: an SDK-style project around it compiles `tests/*.cs`, and some build files of a repository around it still apply to the generated test project (see [Limitations and open points](#limitations-and-open-points-1) of Test Generation). This is not checked. | |
| `--strategy` | `strategy` | A built-in Strategy name, or in the file an object `{ "assembly": …, "type": …, "options": {…} }` (R25). | `record` |
| `--strategy-assembly` | `strategy.assembly` | The `.dll` of a custom Strategy. `--strategy` then names its type, if the assembly holds more than one. | |
| `--strategy-option key=value` (repeatable) | `strategy.options` | Options handed to the Strategy's `Validate`. | none |
| `--timeout` | `timeoutSeconds` | The longest time the Target application may run (R27). For long running applications, it needs to be set to some larger constant by the User. | 600 s |
| `--max-depth` | `maxDepth` | The deepest nesting of a captured value (R29). | 32 |
| `--max-elements` | `maxElements` | The most elements recorded of one array or collection; a longer one keeps its first elements and gets its real `length` (R29). | 100 |
| `--max-string-length` | `maxStringLength` | The longest string recorded, in characters; a longer one is written as `truncated` as a whole (R29). | 1000 |
| `--max-values` | `maxValues` | The most values recorded in one snapshot, nested values included (R29). | 10000 |
| `--max-calls` | `maxCalls` | The most calls recorded in one run (flow 5.f). | 100000 |

The Java CLI options `--parameters`, `--static-method` and `--void-method` are dropped: Mono.Cecil reads the parameters, and whether a method is static or void, from the metadata. A limit that is not a positive integer is reported with `INVALID_ARGUMENTS`.

**Target method signatures** are written as in the C# source: `Namespace.Type.Method(parameter types)`, with the declaring type's full name.

- Parameter types are C# aliases (`int`), full names (`System.Int32`) or names without their namespace, as after a `using` (`Int32`, `List<int>`); a nested type keeps its outer types (`Outer.Inner`). They may be arrays (`int[]`), nullable (`int?`) or generic types (`List<int>`), and may have a `ref`, `out` or `in` modifier.
- Nested types are written with dots, as in the source, e.g. `Com.Example.Outer.Inner.Run()`.
- Generic types and methods are written with their type parameters, e.g. `Com.Example.Box<T>.Put(T)` or `Com.Example.Util.Max<T>(T,T)`. Type parameters are matched by count. The open definition is selected, so every instantiation is recorded.
- A signature that matches more than one method, e.g. `Foo(Node)` when the type has both `Foo(A.Node)` and `Foo(B.Node)`, is ambiguous and is reported with `MISSING_TARGET_METHODS`.
- `run.json` keeps each signature as the User wrote it.
- The methods that cannot be written this way are listed in the [Limitations and open points](#limitations-and-open-points-4) of [Instrumentation](#instrumentation).

**Fields are bound to the Target methods that can read them.** The woven code reads a field directly in IL, so a field is bound only where the runtime allows that access:

- A static field is bound to every Target method that can access it; a `private` field of another type, for example, is not bound. A static field of a generic type is bound only to the Target methods of that type, where its instantiation is known.
- An instance field is read from `this`. It is bound to the instance Target methods whose type is the field's declaring type or derives from it, if they can access it; a `private` field of a base type is not bound to the methods of a derived type. Static Target methods have no `this`, so no instance field is bound to them.
- A constant (`const`) has no storage, so it is never bound.
- A field whose type is or contains a pointer or function pointer, i.e. one whose type name shows one, e.g. `int*[]`, is never bound, because its value can be neither recorded nor rebuilt.

A field that is bound to no Target method is reported with `MISSING_TARGET_METHODS`, and the message says why. The fields are the variables of R1 (see Target method in the [List of Terms](documentation.md#list-of-terms)).

#### Components

```mermaid
flowchart LR
  CLI["Cli: controller"] --> STAGE
  subgraph AN["Analysis"]
    STAGE["AnalysisStage"]
    LOADER["StrategyLoader"]
    REC["RecordStrategy"]
    TB["TraceBuilder"]
    RSB["RunSummaryBuilder"]
  end
  INS["Instrumentation"]
  CUSTOM["Custom Strategy (user assembly)"]
  CORE["Core: contract model, SessionDirectory, Strategy API"]
  APP["Instrumented Target application"]
  STAGE --> LOADER
  LOADER --> REC
  LOADER -. "loads" .-> CUSTOM
  CLI -- "constructs" --> INS
  STAGE -- "IInstrumentation.Resolve" --> INS
  REC -- "IInstrumentation" --> INS
  STAGE --> TB
  STAGE --> RSB
  INS -- "starts" --> APP
  APP -- "recording" --> INS
  AN --> CORE
  INS --> CORE
  CUSTOM --> CORE
```

Every Strategy, `RecordStrategy` as well as a custom one, uses the `Instrumentation` services only through the `IInstrumentation` that the `Cli` constructs and the stage passes in its `AnalysisContext`. A custom Strategy references `Core` only.

#### Flow

The numbers are the steps of [analysis.md](use-cases/analysis.md).

```mermaid
sequenceDiagram
  participant CLI as Cli
  participant ST as AnalysisStage
  participant INS as IInstrumentation
  participant LD as StrategyLoader
  participant S as IAnalysisStrategy
  participant SD as SessionDirectory
  CLI->>CLI: 1. parse options and Run configuration into AnalysisRequest
  CLI->>ST: Validate(request)
  ST->>ST: 2. Target application exists and is a .NET assembly
  ST->>INS: 3. Resolve(application, methods, fields)
  INS-->>ST: ResolvedTargets (or every missing method and field)
  ST->>LD: 4. Load(strategy selection)
  LD-->>ST: IAnalysisStrategy, after its Validate(options)
  ST-->>CLI: AnalysisPlan
  CLI->>ST: Run(plan)
  ST->>SD: remove the files of an earlier run, or for the record command empty the directory and write request.json (R33), then write .dotreplay/target.json
  ST->>S: 5. Run(context)
  S->>INS: Instrument, Run with timeout, Read recording
  S-->>ST: StrategyResult (calls, threads, findings, end)
  ST->>ST: 6. TraceBuilder, RunSummaryBuilder
  ST->>SD: write trace.json, then run.json (atomic)
  ST->>SD: remove .dotreplay/instrumented/ and .dotreplay/recording/ (R33)
  ST-->>CLI: StageReport
  CLI->>SD: write Manifest
```

When the Target application hangs or crashes (flows 5.b and 5.c), the run ends early, but the stage still writes what it has. When the User cancels (flow \*.a), the Cli cancels the `CancellationToken`, and the same path runs with `End = Cancelled` and `CANCELLED`:

```mermaid
sequenceDiagram
  participant S as RecordStrategy
  participant R as TargetProcessRunner (through IInstrumentation)
  participant RD as RecordingReader (through IInstrumentation)
  participant ST as AnalysisStage
  S->>R: Run(launch, timeout)
  R->>R: timeout fires: kill the process tree
  R-->>S: TargetRun (timed out)
  S->>RD: Read(recording folder, maxCalls)
  RD-->>S: calls so far (a torn last line is dropped)
  S-->>ST: StrategyResult with End = TimedOut
  ST->>ST: trace.json with the calls so far (possibly none), run.json status failed
  ST-->>ST: StageReport PARTIAL, TIMEOUT
```

When validation fails (flows 2.a, 3.a and 4.a), `AnalysisStage.Validate` removes the files of an earlier run as `Run` does (R33; for the `record` command, it empties the Session directory and writes `request.json` first), writes `run.json` with status `failed` through `RunSummaryBuilder`, and then throws a `StageError`. `AnalysisStage.Run` also writes `run.json` with status `failed` and throws a `StageError` for the errors that keep no output (flows 5.d and 5.e). Both methods turn any unexpected exception into `INTERNAL_ERROR` in the same way (flow \*.c). The Cli turns a `StageError` into the standard error output, the Manifest and the exit code; it never writes `run.json`. `Validate` is short and does not watch the cancellation, as in [Test Running](#test-running). `Run` checks it before it runs the Strategy, so a Ctrl+C during a validation that passes ends the stage with `CANCELLED` and no calls. It checks it again before its final writes, i.e. before it builds and writes its output: if the User cancelled by then, the stage reports `CANCELLED` with the calls returned, whatever the `RunEnd`.

#### Interface design

The public Strategy API lives in `Core`, so that a custom Strategy needs only `Core`:

```csharp
public interface IAnalysisStrategy
{
    string Name { get; }                       // e.g. "record"
    string TraceMode { get; }                  // run.json traceMode, e.g. "naive"
    RecordedFields Recorded { get; }           // run.json recorded: whether calls have exit and outcome
    void Validate(StrategyOptions options);    // throws StrategyException -> INVALID_STRATEGY
    StrategyResult Run(AnalysisContext context, CancellationToken cancellation);
        // InstrumentationException -> INSTRUMENTATION_FAILED; any other exception -> STRATEGY_FAILED
}

public sealed record AnalysisContext(
    TargetApplication Application,             // assembly path, arguments (memory only), source, working folder
    IReadOnlyList<TargetMethod> Targets,       // TargetId = position in --method order
    TimeSpan Timeout,
    RecordingSettings Settings,                // value limits and maxCalls
    string WorkDirectory,                      // <Session directory>/.dotreplay
    IInstrumentation Instrumentation);         // constructed by the Cli; the same one the stage uses

public sealed record StrategyResult(
    IReadOnlyList<RecordedCall> Calls,         // in any order; each has a call id, timestamps and a per-thread number
    IReadOnlyList<RecordedThread> Threads,     // only the threads that started a call
    IReadOnlyList<Finding> Findings,           // empty for record
    bool CallLimitReached,                     // maxCalls was reached: the stage reports PARTIAL
    RunEnd End);

public abstract record RunEnd
{
    public sealed record Completed(int ExitCode) : RunEnd;
    public sealed record TimedOut(TimeSpan After) : RunEnd;
    public sealed record Crashed(string Reason) : RunEnd;
    public sealed record Cancelled : RunEnd;
}
```

A Strategy returns the calls collected so far together with `TimedOut`, `Crashed` or `Cancelled`. It does not push calls to a sink while the Target application runs: the Recorder already keeps them in files, so the result is read once, when the process has ended. If a Strategy throws `OperationCanceledException` after the User cancelled, the stage reports `CANCELLED` with no calls.

`IProcessRunner` and `IInstrumentation`, through which the stage and the Strategy use `Instrumentation`, are specified under [Core](#core).

The stage itself:

```csharp
public sealed class AnalysisStage(
    IInstrumentation instrumentation, StrategyLoader strategies,
    SessionDirectory session, TimeProvider clock)
{
    public AnalysisPlan Validate(AnalysisRequest request);   // throws StageError
    public StageReport Run(AnalysisPlan plan, CancellationToken cancellation);
        // returns COMPLETE or PARTIAL; throws StageError for an error that keeps no output
}
```

`AnalysisRequest` and `StrategySelection` are defined under [Controller](#controller), which builds them.

`AnalysisPlan` can only be created by `Validate`, so `Run` never sees an input that was not validated.

#### Types

The other types of the Strategy API are immutable records, except `StrategyException`, which is a class:

- `RecordedFields(Exit, Outcome)`: whether the calls have an exit and an outcome, as `recorded` of `run.json` says. Like the other records of `run.json`, it keeps the keys it does not know (see [Core](#core)).
- `Finding(Kind, Detector, Calls, Threads)` (O1): a `deadlock` or `dataRace` with its `detector` label; it refers to calls by `CallId` and to threads by log id. O1 adds the other keys of the SharpDetect experiment's design.
- `StrategyOptions(Values)`: the `--strategy-option` pairs, keys and values as text. `StrategyException(Message)`: thrown by a Strategy's `Validate`; its message becomes that of `INVALID_STRATEGY`.

The other `Core` types of the interfaces above, e.g. `TargetApplication`, `RecordedCall` and `ContractValue`, are specified under [Core](#core).

#### Class design

```mermaid
classDiagram
  class IAnalysisStrategy {
    <<interface>>
    +Name string
    +TraceMode string
    +Recorded RecordedFields
    +Validate(options)
    +Run(context, cancellation) StrategyResult
  }
  class IProcessRunner {
    <<interface>>
  }
  class IInstrumentation {
    <<interface>>
  }
  class AnalysisStage {
    +Validate(request) AnalysisPlan
    +Run(plan, cancellation) StageReport
  }
  class StrategyLoader {
    +Load(selection) IAnalysisStrategy
  }
  class RecordStrategy
  class TraceBuilder {
    +Build(targets, result, recorded)$ TraceFile
  }
  class RunSummaryBuilder {
    +Build(signatures, targets, trace, strategy, report, createdAt)$ RunFile
  }
  IAnalysisStrategy <|.. RecordStrategy
  IProcessRunner <|-- IInstrumentation
  AnalysisStage --> StrategyLoader
  AnalysisStage --> IInstrumentation
  AnalysisStage --> TraceBuilder
  AnalysisStage --> RunSummaryBuilder
  StrategyLoader --> IAnalysisStrategy
  RecordStrategy --> IInstrumentation
```

| Class | Module | Responsibility |
| --- | --- | --- |
| `AnalysisStage` | Analysis | Validates the request in the order of the use case, removes the files of an earlier run, or, when the request has a `RecordRequest` (the `record` command), empties the Session directory and writes `request.json` (R33, see [Modules](#modules)), writes `.dotreplay/target.json`, runs the Strategy, maps `RunEnd` and `CallLimitReached` to the stage status, or reports `CANCELLED` when the User cancelled before its final writes, and writes `trace.json` and `run.json`, also the failed `run.json` of an error. At the end of `Run`, also after an error, it removes the working folders of [Instrumentation](#instrumentation), `.dotreplay/instrumented/` and `.dotreplay/recording/`, with `TryRemoveFolder`; one that cannot be removed is a warning (R33). |
| `StrategyLoader` | Analysis | Returns a validated Strategy. Built-in catalog: `record`. `sharpdetect`, `interleaving` and `fuzzing` are named for O1; until they exist, selecting them gives `INVALID_STRATEGY` ("not available"). A custom Strategy is loaded in its own `AssemblyLoadContext` with an `AssemblyDependencyResolver`, which shares `Core` with the host, so that `IAnalysisStrategy` is the same type on both sides. Before it loads any type, it reads which `Core` version the assembly references. `INVALID_STRATEGY` when the file is missing, the load fails, the assembly references a `Core` of another major version (the message names both versions), the assembly does not hold exactly one matching implementation, or `Validate` throws. A Strategy built against a newer minor version of `Core` is not rejected by this check; it can fail to load, or fail when it uses a member that the host's `Core` lacks. No default Strategy is loaded instead (flow 4.a). |
| `RecordStrategy` | Analysis | The default Strategy: instrument once, run once, read the recording. `TraceMode` is `naive`. `CallLimitReached` is that of the `Recording`. |
| `TraceBuilder` | Analysis | Pure. Takes each call's end from its `Ends`, which `RecordingReader` matched to the `enter` by call id, not by thread, because an `async` call can end on another thread. When a call ends more than once, e.g. an iterator enumerated twice, keeps the end with the earliest timestamp. Sorts the calls by start timestamp, then log id, then per-thread number, and numbers them as `callIndex`. Numbers the threads that started a call in the order of their first call. Copies a call's type arguments to `typeArguments`. Adds the declared type to a top-level `null`. Writes `skipped` for a `captureId` that has no value. Leaves out `exit` and `outcome` when the Strategy's `Recorded` says so. Translates the references in Findings to `callIndex` and `threadId`. |
| `RunSummaryBuilder` | Analysis | Pure. Builds `run.json`: `schemaVersion`, `language` (`dotnet`), `targets[]`, `typeNames`, `traceMode`, `recorded`, `counts.calls`, `status`, `error` and `createdAt`, the time the analysis stage started. `targets[]` lists every requested Target method with its signature as the User wrote it, also when validation failed; a method that was not resolved has `captured: []`. `traceMode` and `recorded` come from the Strategy, and are left out, like `counts`, when there is no Strategy or no `trace.json`. |

The classes of `Instrumentation` and of the Recorder are specified under [Instrumentation](#instrumentation).

`RecordStrategy` decides the run end from the process and the markers, checking these in order:

- **`Cancelled`:** the User cancelled before the process ended, and the process tree was killed if it still ran (`CANCELLED`).
- **Recorder not loaded:** there is no `start` event, so nothing could be recorded, e.g. because the .NET host failed before the Recorder loaded. `RecordStrategy` throws `InstrumentationException` with the exit code (`INSTRUMENTATION_FAILED`).
- **`TimedOut`:** the timeout fired, and the process tree was killed (`TIMEOUT`).
- **`Crashed`:** there is an `unhandled` event, or there is no `processExit` event, e.g. a fatal runtime error or a kill from outside (`TARGET_CRASHED`).
- **`Completed`:** otherwise, whatever the exit code. Many applications exit with a non-zero code on purpose. The exit code is printed to the standard output.

#### Output

Type names in `run.json` and `trace.json`, whether read with Mono.Cecil or by reflection, are C# full names without aliases: `.` also between nested types, the type arguments in `<>` after the type they belong to and separated by `,` (`Ns.Outer<System.Int32>.Inner`, unlike Mono.Cecil's full name), C# array brackets (`System.Int32[]`, `System.Int32[,]`), `System.Nullable<System.Int32>` for `int?`, a generic parameter by its name (`T`), a pointer with `*` after its element type (`System.Int32*`), and a function pointer as `delegate*<…>` with its parameter types and then its return type, without its calling convention and the modifiers of its parameters and return type, e.g. `delegate*<System.Int32,System.Void>`. A `ref`, `out` or `in` parameter has the type it refers to, and a Target method's `signature` stays as the User wrote it.

`run.json`:

- `targets[i].targetId` is `i`, in the order of `--method`, and `signature` is the method as the User wrote it. `captured` lists the arguments, then the bound fields; it is `[]` for a method that was not resolved (flow 3.a). An argument without a name in the metadata is named `arg<position>`, and two fields with the same name are written `Type.field`.
- `traceMode` is the Strategy's `TraceMode`, and `recorded` is the Strategy's `Recorded`: `{ "exit": true, "outcome": true }` for `record`.
- `typeNames` maps each type name used in the run to its short name, if that differs: the C# alias (`int`), else the part after the last `.` outside `<>`, with type arguments and array and pointer elements shortened alike, e.g. `System.Collections.Generic.List<System.Int32>` → `List<int>` and `System.Int32[]` → `int[]`.
- `status` is `ok` when the stage ended without an error, otherwise `failed`, with `error` set to `"<CODE>: <message>"`. The `run.json` column of [Failures](#failures) lists each case.

`trace.json`:

- Every value has `type`, as the contract requires, also a `null`, `skipped` or `truncated` value: the runtime type of the value, or its declared type when there is no value (for a captured argument or field, its type in `captured`).
- Every call has `target`. A call that threw has an `exit` snapshot and `outcome: threw`. A call that did not finish has `exit: null` and no `outcome`.
- A run that recorded no calls has an empty `calls` array. It is valid, and test generation makes an empty Test suite from it.
- `threads[]` is always written by `record` and lists the threads that started a call: `nativeId` is the managed thread id as text, and `name` is the thread's name at its first call. Managed thread ids are reused, so two threads can have the same `nativeId`, but never the same `threadId`. Every call has `thread`: the thread that entered it.
- `typeArguments`: an optional object on calls of generic methods and of methods of generic types, e.g. `{ "type": [{ "name": "T", "type": "System.Int32" }], "method": [{ "name": "U", "type": "System.String" }] }`. `type` lists the type arguments of the method's declaring type, those of its outer types first, and `method` lists those of the method. Both are in the order of the generic parameters in the metadata, so two type parameters with the same name do not clash. The tests need it to repeat the call. `captured.type` stays the declared type (`T`). The key is a DotReplay addition, which readers of contract v1 ignore.
- `findings` (O1, concurrency Strategies only): a list of Findings of kind `deadlock` or `dataRace`, as designed in the SharpDetect experiment, except that each Finding carries its own `detector` label, which the experiment wrote once at the top level. They refer to `threadId` and `callIndex`. The key is a DotReplay addition, which contract v1 allows, and the only one for Findings. If the contract later adds its own `findings` key, DotReplay has to follow it.

`request.json`, only when the `record` command started the stage: the Record request as it was read, `dotnet.args` included (see the [Controller](#limitations-and-open-points-3) limitation "Application arguments in `request.json`").

Backend-private files in the Session directory:

- `.dotreplay/target.json`: the assembly path, the source folder and the folder the Target application runs in, which test generation needs. `Run` writes it before the Strategy runs, first, or right after `request.json` under the `record` command. The application arguments are not stored (R18).
- `.dotreplay/instrumented/` and `.dotreplay/recording/`: the working folders of [Instrumentation](#instrumentation) (R33).

`request.json`, `.dotreplay/target.json`, `trace.json` and `run.json` are written atomically (see [Core](#core)), in the order shown under Flow (R28). `request.json` is the first file the stage writes, as the contract requires.

#### Failures

This section describes who raises each error and value marker of [errors.md](errors.md) in the analysis stage, and what each one writes.

| Code | Raised by | Manifest | `run.json` | `trace.json` | Exit code |
| --- | --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS` | `Cli` | not written | not written | not written | 1 |
| `MISSING_TARGET_APPLICATION` | `AnalysisStage`, also when `IInstrumentation.Resolve` cannot read the assembly | `FAILED` | `failed` | not written | 1 |
| `MISSING_TARGET_METHODS` | `AssemblyInspector` | `FAILED` | `failed` | not written | 1 |
| `INVALID_STRATEGY` | `StrategyLoader` | `FAILED` | `failed` | not written | 1 |
| `INSTRUMENTATION_FAILED` | `InstrumentationService` (see [Instrumentation](#failures-4)), or `RecordStrategy` when there is no `start` event → `AnalysisStage` | `FAILED` | `failed` | not written | 1 |
| `STRATEGY_FAILED` | `AnalysisStage`, for any other exception from `Strategy.Run` | `FAILED` | `failed` | not written | 1 |
| `TIMEOUT` | `TargetProcessRunner` → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| `TARGET_CRASHED` | `RecordingReader` markers → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| `CANCELLED` | `Cli` (Ctrl+C) → `TargetProcessRunner` or `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 130 |
| `SESSION_DIRECTORY_ERROR` | `SessionDirectory` | `FAILED`, if it can be written | `failed`, if it can be written | not written | 1 |
| `INTERNAL_ERROR` | `AnalysisStage`, or `Cli` outside the stage | `FAILED` | `failed`, if raised in the stage | not written | 1 |
| `maxCalls` reached (no error code) | `CallRecorder`, `RecordingReader` → `AnalysisStage` | `PARTIAL` | `ok` | the first `maxCalls` calls | 0 |
| value markers `UNSUPPORTED`, `TRUNCATED` | `ValueSerializer`, `CallRecorder` | `COMPLETE` | `ok` | written | 0 |

For `PARTIAL`, the error code and message are still printed to the standard error output. Every error is printed as `Error: <CODE>: <message>`. `.dotreplay/target.json` is written before the Strategy runs, so it exists whenever `trace.json` does.

#### Limitations and open points

- **Instrumentation:** the limitations of weaving, recording and running the Target application are listed under [Instrumentation](#limitations-and-open-points-4).
- **Copy of the Target application (R18):** `.dotreplay/instrumented/` holds a copy of the Target application's folder, possibly with configuration files that contain secrets. It is a working folder, removed at the end of the stage; if it cannot be removed, the warning says that it may hold secrets, and the next analysis removes it.
- **Memory:** `StrategyResult` and `TraceBuilder` hold every recorded call in memory: up to `maxCalls` calls, each with an entry snapshot and the exit snapshots of its ends, each of up to `maxValues` values.
- **Test running:** a Test suite that no longer builds, e.g. after the User changed a signature, cannot be run: test running reports `TEST_BUILD_FAILED` with the build errors (see [Test Running](#test-running)). After a changed signature, the User starts a new full run.

### Test Generation

This section implements the [test_generation.md](use-cases/test_generation.md) use case.

> **NOTE:** This section specifies how the stage is built. It covers R4, R10, R11, R12 (in part), R13, R22, R23, R26, R28, R30, R31 and R33. For R30, the stage accepts `threads` and `findings`. R8 (O1) is left open, and R32 is future work.
> 
> In the full run, the design reproduces the Calculator output of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay).

#### Inputs

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--run-dir` | | The Session directory. Required. The full run uses its own Session directory instead. It is not checked to be a Session directory: if it exists, test generation removes its `tests.json`, `results.json` and both copies of the test project, and the Manifest is written into it, also when validation fails. | |
| `--max-argument-combinations` | `maxArgumentCombinations` | The most tests generated in total, over all Target methods (R31). | 1000 |
| `--generator` | `generator` | The test generator. `exhaustive` (Exhaustive combinatorial testing) is the only one in the main goals. | `exhaustive` |

**Options.** `generate-tests` takes its options from the command line only. The full run reads them from the command line or from the Run configuration. A limit that is not a positive integer, or an unknown generator, is reported with `INVALID_ARGUMENTS`.

**What the stage reads:**

- `trace.json` (the Analysis output file) and `run.json`. A `run.json` with status `failed` is accepted when `trace.json` exists. This lets tests be generated from the calls of a `PARTIAL` analysis ([pipeline_run.md](use-cases/pipeline_run.md) 2.b).
- `.dotreplay/target.json`: the path of the Target application's assembly, the source folder and the folder the Target application ran in.
- The Target application's assembly, and its `.pdb` if there is one. Both are only read, never run.
- The analysis entry of the Manifest. The Cli reads it and passes it in the request, and it decides the `status` of `run.json` (see Output). A Manifest that cannot be read counts as having no entry, and the Cli prints a warning.

#### Components

```mermaid
flowchart LR
  CLI["Cli: controller"] --> STAGE
  CLI -- "names, generators" --> CAT
  subgraph GEN["Generation"]
    STAGE["GenerationStage"]
    READER["AnalysisOutputReader"]
    RES["TargetResolver"]
    CAT["TestGenerators"]
    subgraph GENS["Test generators (swappable)"]
      EXH["ExhaustiveGenerator"]
      CONC["ConcurrencyGenerator (O1)"]
    end
    CODE["TestCodeWriter"]
    VAL["ValueRebuilder"]
    SRC["SourceLocator"]
    CHK["CompileChecker"]
    PROJ["TestProjectWriter"]
    RSU["RunSummaryUpdater"]
  end
  CORE["Core: contract model, SessionDirectory, MethodSignature"]
  ROSLYN["Roslyn"]
  APP["Target application assembly"]
  TESTS[("tests/ and .dotreplay/tests/: generated test project")]
  STAGE --> READER
  STAGE --> RES
  CAT --> EXH
  STAGE -. "runs the selected one" .-> EXH
  STAGE -. "runs it on Findings (O1)" .-> CONC
  STAGE --> CODE
  STAGE --> CHK
  STAGE --> PROJ
  STAGE --> RSU
  CODE --> VAL
  CODE --> SRC
  RES --> ROSLYN
  CHK --> ROSLYN
  ROSLYN -- "reads metadata" --> APP
  SRC -- "reads .pdb" --> APP
  PROJ -- "writes" --> TESTS
  GEN --> CORE
```

Generation references only `Core` and Roslyn (`Microsoft.CodeAnalysis.CSharp`), not `Instrumentation`. Roslyn reads the Target application's metadata, and the compile check needs Roslyn anyway. The test generators are built in (see [Structure](#structure)), so `ITestGenerator` lives in Generation, not in `Core`. They are swappable. `TestGenerators` lists the ones that can be selected: the `Cli` checks the selected name against it before any stage starts, and passes its generators to `GenerationStage`, which runs the selected one. The concurrency generator is not selected: it runs in addition whenever `trace.json` has Findings (O1). As in [Structure](#structure), dotted arrows are run-time choices.

#### Flow

The numbers are the steps of [test_generation.md](use-cases/test_generation.md).

```mermaid
sequenceDiagram
  participant CLI as Cli
  participant ST as GenerationStage
  participant RD as AnalysisOutputReader
  participant RS as TargetResolver
  participant G as ITestGenerator
  participant CC as CompileChecker
  participant SD as SessionDirectory
  CLI->>CLI: parse options, read the Manifest's analysis entry into GenerationRequest
  CLI->>ST: Validate(request)
  ST->>ST: find the selected ITestGenerator by its Name
  ST->>RD: 1. Read(run.json, trace.json)
  RD-->>ST: targets and CombinationSpaces
  ST->>RS: 1. Resolve(target.json, targets)
  RS-->>ST: TestableTargets
  ST-->>CLI: GenerationPlan
  CLI->>ST: Run(plan)
  ST->>SD: remove the outputs of an earlier test generation (R33)
  Note over ST,G: O1: when trace.json has Findings, the concurrency generator runs first
  loop until the generator ends or the User cancels
    ST->>G: 2. next TestCases
    ST->>ST: TestCodeWriter writes them as a batch of test methods
    ST->>CC: 3. Check(batch)
    CC-->>ST: tests that compile, TEST_COMPILE_ERROR faults
    ST->>ST: TestProjectWriter appends them to the temporary sources, SessionDirectory to the temporary tests.json
  end
  ST->>SD: copy the project to tests/, move it to .dotreplay/tests/, write tests.json, results.json, run.json
  ST->>ST: remove .dotreplay/generation/ (R33)
  ST-->>CLI: StageReport
  CLI->>SD: write Manifest
```

**Validation order.** Step 1 checks, in this order:

1. `trace.json` and `run.json` exist (1.a).
2. Both are valid, and the Manifest's analysis entry, if any, is not `FAILED` (1.b).
3. `.dotreplay/target.json` exists (1.a) and is valid (1.b).
4. The Target application and every Target method still resolve (1.b).

When `--run-dir` does not exist, the stage reports `MISSING_ANALYSIS_OUTPUT` and writes nothing. When validation fails, `GenerationStage.Validate` removes the outputs of an earlier test generation, writes `run.json` with status `failed` through `RunSummaryUpdater`, if `run.json` can be read, and throws a `StageError`.

**Cancellation.** When the User cancels, the stage stops after the current test and keeps the tests that passed the compile check. It drops the batch that is not yet checked, because those tests may not compile. If the User cancels during `Validate`, `Validate` removes the outputs of an earlier test generation and writes an empty `tests.json` and `results.json`. It then writes `run.json` with status `failed` and `counts.tests` 0, if `run.json` can be read, and throws `StageError(CANCELLED)`. The Cli records `CANCELLED` as `PARTIAL`, as [errors.md](errors.md) requires.

**Unexpected exceptions.** Any unexpected exception in the stage becomes `INTERNAL_ERROR`. An unexpected failure that the Cli raises outside the stage is passed to `GenerationStage.Fail`, which writes `run.json` in the same way. So the Cli itself never writes `run.json`.

#### Interface design

```csharp
// Generation module: generators are built in, never loaded from user assemblies.
public static class TestGenerators
{
    public static IReadOnlySet<string> Names { get; }                    // the selectable ones: "exhaustive"
    public static IReadOnlyList<ITestGenerator> Selectable();            // one new instance of each
}

public interface ITestGenerator
{
    string Name { get; }                                   // e.g. "exhaustive"
    GeneratorOutput Generate(GenerationContext context, CancellationToken cancellation);
}

public sealed record GenerationContext(
    IReadOnlyList<TestableTarget> Targets,                 // by targetId
    IReadOnlyList<CombinationSpace> Spaces,                // one per Target method and typeArguments
    int MaxArgumentCombinations,                           // over all Target methods
    IReadOnlySet<int> ClaimedCalls);                       // calls in tests of the concurrency generator; empty until O1
    // O1 adds the threads and findings that the concurrency generator reads.

public sealed record GeneratorOutput(
    IEnumerable<TestCase> Tests,                           // lazy, in tests.json order
    LimitReport? Limit);                                   // set when the limit leaves combinations out (flow 2.a);
                                                           // known before the first test

public sealed record TestCase(
    string TestId,                                         // "Com.Example.CalculatorTest#TestAdd_Scenario1"
    TestableTarget Target,
    TypeArguments? TypeArguments,                          // from trace.json typeArguments
    IReadOnlyList<ContractValue> Values,                   // by captureId, from entry snapshots
    IReadOnlyList<int> CallIndices);                       // ascending; empty for a synthetic test

public sealed class GenerationStage(
    TargetResolver resolver, IReadOnlyList<ITestGenerator> generators,   // TestGenerators.Selectable()
    CompileChecker compiler, SessionDirectory session)
{
    public GenerationPlan Validate(GenerationRequest request, CancellationToken cancellation);  // throws StageError
    public StageReport Run(GenerationPlan plan, CancellationToken cancellation);
        // returns COMPLETE or PARTIAL; throws StageError for an error that keeps no output
    public void Fail(string runDirectory, StageError error);
        // an error the Cli raises outside the stage: removes the earlier outputs, writes the failed run.json
}

public sealed record GenerationRequest(
    string RunDirectory, int MaxArgumentCombinations, string Generator,
    StageReport? Analysis);                                // the Manifest's analysis entry; null if there is none
```

`GenerationPlan` can only be created by `Validate`. `TestableTarget` is a Target method of `run.json` (its `targetId`, `MethodSignature` and `captured`) with what `TargetResolver` finds out about it. `LimitReport(CombinationsLeftOut, CallsWithoutTest)` holds what the limit leaves out, for the `PARTIAL` message (see Output); the stage adds the calls of removed tests. The stage uses these `Core` types (see [Core](#core)):

- `SessionDirectory`, with its `TraceReader`, to read the calls of `trace.json` one at a time, and its `TestsWriter`, to write `tests.json` one test at a time into a temporary file.
- `RunFile`, `TraceCall` and `TestEntry`, and an empty `ResultsFile`.
- `TargetApplication`, read from `.dotreplay/target.json`.
- `MethodSignature` and `TypeName`.
- `ContractValue` and `TypeArguments`.
- `StageError`, `StageReport` and `SessionFileException`.

#### Class design

```mermaid
classDiagram
  class ITestGenerator {
    <<interface>>
    +Name string
    +Generate(context, cancellation) GeneratorOutput
  }
  class GenerationStage {
    +Validate(request, cancellation) GenerationPlan
    +Run(plan, cancellation) StageReport
    +Fail(runDirectory, error)
  }
  class TestGenerators {
    +Names IReadOnlySet~string~$
    +Selectable()$ IReadOnlyList~ITestGenerator~
  }
  ITestGenerator <|.. ExhaustiveGenerator
  ITestGenerator <|.. ConcurrencyGenerator
  TestGenerators --> ExhaustiveGenerator
  GenerationStage --> AnalysisOutputReader
  GenerationStage --> TargetResolver
  GenerationStage --> ITestGenerator
  GenerationStage --> TestCodeWriter
  GenerationStage --> CompileChecker
  GenerationStage --> TestProjectWriter
  GenerationStage --> RunSummaryUpdater
  AnalysisOutputReader --> CombinationSpace
  ExhaustiveGenerator --> CombinationSpace
  ExhaustiveGenerator --> TestNaming
  TestCodeWriter --> ValueRebuilder
  TestCodeWriter --> SourceLocator
```

All classes are in the Generation module.

| Class | Responsibility |
| --- | --- |
| `GenerationStage` | <ul><li>Validates in the order given under Flow.</li><li>Removes the outputs of an earlier test generation (R33).</li><li>`Validate` finds the selected generator: the one whose `Name` is the request's `Generator`. `Run` runs it; in O1, when `trace.json` has Findings, it first runs the concurrency generator, whose calls the selected generator leaves out (`ClaimedCalls`).</li><li>Passes their tests in batches through `TestCodeWriter` and `CompileChecker` to `TestProjectWriter`, and writes the outputs.</li><li>Reports `PARTIAL` when the limit left combinations out or a test was removed.</li><li>Writes the failed `run.json` of an error.</li></ul> |
| `TestGenerators` | Static. The catalog of the selectable test generators, all built in: for now only `exhaustive` (`ExhaustiveGenerator`, the default); others can be added (see [Structure](#structure)). `Names` serves `RequestBuilder`, which reports any other name with `INVALID_ARGUMENTS`, and `Selectable` creates the generators that `StageFactory` passes to `GenerationStage` (see [Controller](#controller)). The concurrency generator is not in it, because it is never selected; how it is created is left to O1. |
| `AnalysisOutputReader` | Reads `run.json`, then `trace.json` call by call, never the whole file at once. <ul><li>Checks `schemaVersion` 1, `language` `dotnet`, the contract's rules 1, 2, 3 and 9, and `counts.calls` (rule 7). A violation is `INVALID_ANALYSIS_OUTPUT`.</li><li>Replaces a `ref` that points into another captured value of the same snapshot by a copy of that object, so that each value stands alone.</li><li>Groups the calls by Target method and `typeArguments`, and builds one `CombinationSpace` per group from their entry snapshots.</li><li>Keeps `threads` and `findings` for the concurrency generator (R30).</li></ul> |
| `TargetResolver` | Resolves each Target method of `run.json` with Roslyn, in the assembly named by `.dotreplay/target.json`. It converts the signature with the same rules as `AssemblyInspector` of [Instrumentation](#instrumentation), and a shared test checks that both resolve it alike. It returns a `TestableTarget` with: <ul><li>whether the method is static, and whether the test project can access it;</li><li>its parameter modifiers and its return shape: value, `void`, `Task`/`ValueTask`, iterator or async iterator;</li><li>how to create the receiver: its parameterless constructor, else an uninitialized object; none for an abstract type or an interface;</li><li>each captured field: static, `readonly`, accessible.</li></ul> A missing assembly or Target method, or a signature that now matches several methods, e.g. after a new overload, is `INVALID_ANALYSIS_OUTPUT`, and the User runs the analysis again. |
| `CombinationSpace` | Immutable. For one group, it holds the distinct entry values of each captured argument and field, in the order of their first call. Values are compared by content, with object `id`s renumbered. <ul><li>Combinations are numbered by their position in the product (a `BigInteger`); the first `captureId` varies slowest.</li><li>It also lists the positions of the recorded calls, with their `callIndex`.</li><li>An `out` parameter is not a dimension.</li></ul> |
| `ExhaustiveGenerator` | Exhaustive combinatorial testing (R31). <ul><li>Keeps the combinations of recorded calls of all Target methods first. Then it fills the rest of the `maxArgumentCombinations` limit with synthetic combinations, one Target method after another in `targetId` order.</li><li>If the recorded combinations alone exceed the limit, it keeps the first ones in `targetId` order, then product order.</li><li>It works out which positions to emit from the spaces, without walking the whole product, and emits each Target method's tests in product order.</li><li>A test's `callIndices` are the recorded calls with its combination, without the `ClaimedCalls`.</li></ul> |
| `ConcurrencyGenerator` | O1. One test per Finding, as in the SharpDetect experiment. It replays the Finding's calls on their threads, started together. A deadlock fails on a timeout, and a data race on a lost update. O1 decides where its tests go in `tests.json` and whether they count toward the limit. Until O1, the stage prints a warning that `findings` get no tests, and `threads` are not used (R8 open). |
| `TestNaming` | Pure. The `testId` is `<namespace>.<type>Test#Test<method>_Scenario<n>`. `<n>` is the combination's 1-based position in the product of its Target method. The part before `#` is the test class and the part after it the test method, so that test running can find the test. <ul><li>Nested types are joined with `_`, and a generic type gets its arity, e.g. `Box_1Test`.</li><li>The groups of a generic Target method follow one another in the order of their first call.</li><li>Overloaded Target methods of one type add the simple names of their parameter types, e.g. `TestAdd_Int32_Int32_Scenario1`. Every character that is not a letter, a digit or `_` becomes `_`. If two names still clash, the `targetId` is added.</li></ul> A `testId` depends only on its combination, so it also stays the same when the limit changes. This goes beyond rule 5. `name` and `group` in `tests.json` are the parts after and before `#`. |
| `ValueRebuilder` | Pure. Turns a contract value into C# that creates it: <ul><li>a literal for a `primitive` or `string` value, also for one the contract writes as a string (a large integer, `NaN`, `±Infinity`, a `char`); an enum as a cast of its number; `null`;</li><li>arrays;</li><li>collections of `System.Collections`, `.Generic` and `.Concurrent`, through a constructor that takes their elements or a collection initializer: a stack (`Stack<T>`, `ConcurrentStack<T>`, `Stack`) or a `ConcurrentBag<T>` from its elements in reverse order, because it enumerates the last added first, and a dictionary from the key and value of each recorded entry (`KeyValuePair` or `DictionaryEntry`);</li><li>objects, created like a receiver, with each recorded field set through `ReplaySupport`. A field key without a `.` outside `<>` names the field of the object's type, or of its nearest base type that declares one of that name. A key `<declaring type>.<name>`, the Recorder's form of a hidden field, is split at its last `.` outside `<>`, and the field is set on that base type, which the test names with the arity of each generic type in place of its type arguments, e.g. ``ReplaySupport.SetField(obj, "Com.Example.Base`1", "count", 1)`` for the key `Com.Example.Base<System.Int32>.count`;</li><li>`ref` and `cycle`, which reuse the object already created.</li></ul> It returns a skip reason instead for a `skipped`, `truncated` or `text` value, an array with `length`, a collection type that neither a constructor nor an initializer can fill, a collection that contains itself, directly or through other collections only, a missing snapshot key, a delegate, a reflection type, a type name that `TypeName` cannot parse, e.g. one written by a custom Strategy, and a type that C# cannot name, i.e. a compiler-generated one such as `<>c__DisplayClass0_0` of a closure or `<>f__AnonymousType0` of an anonymous type. None of them is an error. |
| `TestCodeWriter` | Pure. Writes one xUnit test method per `TestCase`. <ul><li>The test creates the receiver and the values, sets the captured fields, and calls the Target method once: directly when the test can access it, else through `ReplaySupport`.</li><li>It writes `[Fact(Skip = reason)]` when a value, a static `readonly` field or the receiver cannot be rebuilt, or a type argument cannot be written in C# (see `ValueRebuilder`).</li><li>A comment names the recorded calls the test reproduces, or says that it is synthetic, and gives the Target method's source line (R12).</li></ul> |
| `SourceLocator` | Finds the file and first line of each Target method in the portable `.pdb` next to the assembly. The path is relative to the source folder; without a source folder it is absolute. Without a `.pdb`, the comment has no source reference. |
| `CompileChecker` | Compiles a batch of tests together with `ReplaySupport.cs`, in memory with Roslyn, with the references and language version of the test project. <ul><li>Removes each test with a compile error and reports `TEST_COMPILE_ERROR` with its first error.</li><li>Compiles the batch again until it is clean.</li><li>An error outside a test method is a defect of the System (`INTERNAL_ERROR`).</li></ul> |
| `TestProjectWriter` | Appends each checked batch to the class files in the working folder `.dotreplay/generation/`, and returns the line of each test method's header, for `location` in `tests.json`. It writes `ReplaySupport.cs`, with the folder the Target application ran in, from `.dotreplay/target.json`, the project file, and its `Directory.*` and `.editorconfig` files (see [Generated test project](#generated-test-project)). At the end, it publishes the project to `tests/` and `.dotreplay/tests/` through `SessionDirectory` (see [Core](#core)). |
| `RunSummaryUpdater` | Pure. Edits `run.json` as read. It changes only `counts.tests`, `status` and `error` (see Output), so that it keeps every key it does not know. |

#### Generated test project

Test generation writes the test project twice: to `.dotreplay/tests/`, which test running builds, and to `tests/`, a copy that the User can open and debug in an IDE. In `tests/`, DotReplay owns only the files below, which include every `*Test.cs` file directly in `tests/`, and keeps any other file, e.g. the `bin/` and `obj/` of an IDE. DotReplay never builds `tests/`, so edits there are not run by `run-tests`, and the next analysis or test generation removes them.

- **`DotReplay.GeneratedTests.csproj`:**
  
  - It targets `net8.0` and pins xUnit v2, the versions of DotReplay's own tests, which `CompileChecker` also uses: `xunit` 2.9.2, `xunit.runner.visualstudio` 2.8.2 and `Microsoft.NET.Test.Sdk` 17.11.1. xUnit v3 builds a test project as an executable with another runner API, which `XunitAdapter` does not use.
  - It references the Target application's assembly at its original path, and the other assemblies of its folder. So the next `run-tests` tests the User's rebuilt fix.
  - It sets no output folder. `run-tests` builds `.dotreplay/tests/` into `.dotreplay/build/`, with the intermediate files in `.dotreplay/build/obj/`, both given on the `dotnet build` command line; an IDE builds `tests/` into its own `bin/` and `obj/`.
- **`ReplaySupport.cs`:** helpers shared by the tests. They:
  
  - create an object, through its parameterless constructor or uninitialized;
  - set a field by reflection: by its name, on the nearest of the object's type and its base types that declares it, or, for a hidden field, on the base type whose `FullName`, taken from its generic type definition if it is generic and with `+` replaced by `.`, equals the given type name, e.g. ``Com.Example.Base`1``;
  - call a non-public method by reflection, and rethrow the original exception with `ExceptionDispatchInfo`, so that the test fails as it would with a direct call.
  
  The file also turns off parallel test execution, because tests set static fields. When the test assembly loads, a module initializer sets the current directory to the folder the Target application ran in during the analysis, if it still exists, so that relative paths resolve as in the recording.
  
- **`<namespace>.<type>Test.cs`:** one file per test class.
- **`Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props` and `.editorconfig`:** MSBuild imports only the nearest of each `Directory.*` file in the project's folder or above it, and the compiler reads each `.editorconfig` up to one with `root = true`. So these keep a repository around the Session directory from changing the build, rejecting the pinned package versions or turning warnings into errors. `Directory.Build.props` also turns off the search for `.globalconfig` files (`DiscoverGlobalAnalyzerConfigFiles` is `false`), `Directory.Build.targets` holds only `<Project />`, `Directory.Packages.props` turns central package management off (`ManagePackageVersionsCentrally` is `false`), and `.editorconfig` holds only `root = true`.
  

The Calculator's first test:

```csharp
// Reproduces call 0 of Com.Example.Calculator.Add(int,int), Calculator.cs line 5.
[Fact]
public void TestAdd_Scenario1()
{
    var receiver = new global::Com.Example.Calculator();
    receiver.Add(1, 2);
}
```

**A test passes when the call returns, and fails when it throws** (`failed` in `results.json`).

- An `async` call is awaited, and an iterator is enumerated to its end.
- The test asserts nothing about the return value or the exit snapshot, because those record the behaviour of the bug.
- A test that hangs is stopped by test running (`TEST_TIMEOUT`).

#### Output

- **`tests.json`:**
  - One entry per checked test, in the order generated: by `targetId`, then in product order.
  - `callIndices` are ascending, and each call is in at most one test (rule 4). A call whose combination the limit left out, or whose test did not compile, is in no test.
  - `testId`s are unique and stay the same until the tests are generated again (rule 5). `results.json` is removed before `tests.json` is written (rule 10, see [Modules](#modules)).
  - `name` is the test method and `group` the full name of the test class: the two parts of the `testId` (see `TestNaming`). `location` gives the test's class file in the copy that the User opens, relative to the Session directory with `/` between folders, e.g. `tests/Com.Example.CalculatorTest.cs`, and the line of the test method's header (`public void TestAdd_Scenario1()`), after its comment and attribute.
- **The test project in `.dotreplay/tests/`, and its copy in `tests/`.** They are not part of the contract.
- **`results.json`:** written empty (`"results": []`), so that no result of an earlier Test suite remains.
- **`run.json`:**
  - `counts.tests` is the number of tests in `tests.json` (rule 7, postcondition 1), also after `CANCELLED`.
  - After an error of this stage, `status` is `failed` and `error` is `"<CODE>: <message>"` (rule 8).
  - The limit, a `TEST_COMPILE_ERROR` fault and a skipped test do not change `status`.
  - Otherwise `status` and `error` come from the Manifest's analysis entry:

| Analysis entry | `status` | `error` |
| --- | --- | --- |
| `COMPLETE`, or `PARTIAL` without a code (the `maxCalls` limit) | `ok` | removed |
| `PARTIAL` with a code (`TIMEOUT`, `TARGET_CRASHED`, `CANCELLED`) | `failed` | the analysis's `"<code>: <message>"` |
| no entry, or an unreadable Manifest | kept as found, so an error of an earlier test generation can remain | kept as found |

For this, the controller must keep the code and message in the Manifest entry of a `PARTIAL` analysis.

**Write order** is the one in the Flow diagram. The first removal covers the outputs listed in [Modules](#modules) (postcondition 2) and a working folder left by an earlier run. The test sources go through a pipeline into `.dotreplay/generation/`, and the entries of `tests.json` into its temporary file (R22, see [Core](#core)). The final writes happen also when the stage stops early, each atomically (`tests.json` by renaming its temporary file) except the copy in `tests/`, and the controller writes the Manifest last (R28).

**Warnings and messages.**

- Each `TEST_COMPILE_ERROR` is printed as a warning to the standard error output.
- The `PARTIAL` message of the Manifest gives:
  - the number of combinations that the limit left out;
  - the number of recorded calls without a test;
  - the number of tests removed.

#### Failures

This section describes who raises each error and fault of [errors.md](errors.md) in the test generation stage, and what each one writes. "Removed" means that the Test suite and `results.json` of an earlier run are removed and none is written. When `--run-dir` does not exist, nothing is written.

| Code | Raised by | Manifest | `run.json` | Test suite | Exit code |
| --- | --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | `Cli` | not written | not written | not changed | 1 |
| `MISSING_ANALYSIS_OUTPUT` | `GenerationStage` | `FAILED` | `failed`, if it can be read | removed | 1 |
| `INVALID_ANALYSIS_OUTPUT` | `AnalysisOutputReader`, `TargetResolver`, `GenerationStage` | `FAILED` | `failed`, if it can be read | removed | 1 |
| `CANCELLED` | `Cli` (Ctrl+C) → `GenerationStage` | `PARTIAL` | `failed`, with `counts.tests` | the tests checked so far | 130 |
| `SESSION_DIRECTORY_ERROR` | `SessionDirectory` | `FAILED`, if it can be written | `failed`, if it can be written | removed | 1 |
| `INTERNAL_ERROR` | `GenerationStage`, `CompileChecker`, or `Cli` outside the stage through `GenerationStage.Fail` | `FAILED` | `failed`, if it can be read | removed | 1 |
| the limit leaves combinations out (no error code) | `ExhaustiveGenerator` | `PARTIAL` | as without an error | the tests within the limit | 0 |
| fault `TEST_COMPILE_ERROR` | `CompileChecker` | `PARTIAL` | as without an error | without the test | 0 |
| a value that cannot be rebuilt (no error code) | `ValueRebuilder`, `TestCodeWriter` | `COMPLETE` | as without an error | the test, skipped | 0 |

#### Limitations and open points

- **Oracle:** a test fails only when the Target method throws or hangs. A wrong result that throws nothing passes. An exception that the method throws on purpose fails the test.
- **Limit:** synthetic combinations fill the limit in `targetId` order, so later Target methods may get only the tests of their recorded calls.
- **Receiver:** its runtime type is not recorded. So the Target method's declaring type is created, and only the captured fields are set. Instance Target methods of abstract types and interfaces get skipped tests.
- **Values not rebuilt (skipped tests):** a test that needs a value that `ValueRebuilder` cannot rebuild, e.g. a `skipped`, `truncated` or `text` value, an array or collection over `maxElements`, a delegate or a compiler-generated type, is skipped with the reason (see `ValueRebuilder`); a Target method whose values are often such can get only skipped tests.
- **Identity:** two captured values that referred to the same object are rebuilt as two objects. A collection's comparer is not recorded, so the default one is used.
- **Static state:** captured static fields are set but not restored, and other static state is shared by the tests of one process. How tests are isolated is decided in Test Running.
- **Enums:** an enum is rebuilt as a cast of its number.
- **`async void` Target methods** cannot be awaited. Whether a later exception fails the test is to be verified in the M3 activity "Analysis of .NET-specific constructs; list of unsupported ones".
- **Shared frameworks:** the test project uses only `Microsoft.NETCore.App`. Target applications on ASP.NET Core or Windows Desktop are to be verified in the M3 activity "Analysis of .NET-specific constructs; list of unsupported ones".
- **NuGet:** building the test project restores the pinned xUnit packages. This needs network access or a local package cache.
- **Build files above the Session directory:** a `NuGet.config` or `global.json` in a folder above it still applies to the build of the test project, e.g. other package sources or another SDK, and so does a `Directory.Build.rsp` when the User builds `tests/` from the command line (see `--output-dir` under [Analyses](#analyses) Inputs).
- **References:** the test project and `CompileChecker` reference every `.dll` in the folder of the Target application's assembly. Native DLLs and copies of framework assemblies of other versions among them can break the build or the compile check.
- **Base directory:** in a test, `AppContext.BaseDirectory` is not the Target application's folder but that of the test host in `run-tests` (see the Test Running limitation "Test host start-up"), or the `bin/` of an IDE. It holds none of the Target application's other files, e.g. configuration files, so a Target method that reads such a file next to the application can behave differently than in the recording.
- **Compile check:** it compiles against the `net8.0` reference assemblies, and the build compiles against the SDK's. A test that passes the check but not the build fails in test running (see the analysis limitation "Test running").
- **R12:** a test's comment gives the Target method's source file and line (`SourceLocator`). The front end opens the test through its `location` in `tests.json`. It can find the Target method's own place only through the test's calls (`callIndices`, then `target` and `signature` in `run.json`) and the `location` that `describe-target` gave for that signature, so not for a synthetic test; no key of the contract links a test to the source of its Target method.
- **R32 (future work):** no filter removes useless tests, and what makes a test useless is not defined.
- **Memory:** the distinct values of every captured argument and field are held in memory while the stage runs.

### Test Running

This section implements the [tests_run.md](use-cases/tests_run.md) use case.

> **NOTE:** This section specifies how the stage is built. It covers R5, R11, R20, R23, R26, R27, R28 and R33. The stage is the contract's `run-tests` command.
> 
> In the full run, the design reproduces the Calculator `results.json` of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay), except `durationMs`. Every test runs in its own process, which settles the test generation's open point "Static state".

#### Inputs

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--run-dir` | | The Session directory. Required. The full run uses its own Session directory instead. It is not checked to be a Session directory: if it exists, `results.json` and the Manifest are written into it, also when validation fails. | |
| `--test` (repeatable) | | A `testId` of the List of selected tests. It selects exactly the test with that `testId`. Only `run-tests` takes it. | all tests |
| `--test-timeout` | `testTimeoutSeconds` | The longest time one test may run, the start-up of its test host included (R27). | the stored timeout, else 10 s |

**Options.** `run-tests` takes its options from the command line only. The full run reads `--test-timeout` from the command line or from the Run configuration, and runs all tests. A timeout that is not a positive integer is reported with `INVALID_ARGUMENTS`. `--test-timeout` is a DotReplay addition to the contract's `run-tests`. A client that follows the contract never passes it, so a test running that is given a timeout stores it in `.dotreplay/test-running.json` once validation has passed, and later test runnings without the option use it.

**What the stage reads:**

- `tests.json`.
- The test project in `.dotreplay/tests/`, through the build (see [Generated test project](#generated-test-project)). It references the Target application's assembly at its original path, so the stage needs no file of the analysis.
- `results.json`, for the earlier results. One that cannot be read counts as having no results, and the stage prints a warning.
- `.dotreplay/test-running.json`, for the stored timeout. One that cannot be read, or whose value is not a positive integer, counts as absent, and the stage prints a warning.

It does not read `run.json`, `trace.json`, `.dotreplay/target.json` or the Manifest, and it never writes `run.json` (rule 8).

#### Components

```mermaid
flowchart LR
  CLI["Cli: controller"] --> STAGE
  subgraph RUN["Running"]
    STAGE["TestRunningStage"]
    READER["TestSuiteReader"]
    SEL["TestSelection"]
    BLD["TestProjectBuilder"]
    HR["TestHostRunner"]
    UPD["ResultsUpdater"]
    HOSTDLL["DotReplay.TestHost.dll"]
  end
  subgraph INS["Instrumentation"]
    RUNR["TargetProcessRunner"]
  end
  CORE["Core: contract model, SessionDirectory, IProcessRunner"]
  SDK["dotnet build"]
  TESTS[(".dotreplay/tests/: generated test project")]
  BUILD[(".dotreplay/build/: test assembly")]
  HOST["Test host process, one per test"]
  STAGE --> READER
  STAGE --> SEL
  STAGE --> BLD
  STAGE --> HR
  STAGE --> UPD
  CLI -- "constructs" --> RUNR
  BLD -- "IProcessRunner" --> RUNR
  HR -- "IProcessRunner" --> RUNR
  RUNR -- "starts" --> SDK
  SDK -- "builds" --> TESTS
  SDK -- "writes" --> BUILD
  RUNR -- "starts" --> HOST
  HOSTDLL -. "runs inside" .-> HOST
  HOST -- "loads" --> BUILD
  HOST -- "result file" --> HR
  RUN --> CORE
  INS --> CORE
```

Running references only `Core`. It starts its processes through `IProcessRunner`, which the `Cli` gives it as a `TargetProcessRunner`, so `run-tests` never needs the recording instrumentation, as the contract requires. It references neither Generation nor Roslyn (R11, R23). It finds the test project at `.dotreplay/tests/DotReplay.GeneratedTests.csproj` and splits each `testId` at its first `#` into the test class and the test method, as [Test Generation](#test-generation) writes them. `DotReplay.TestHost.dll` is described under Test host.

#### Flow

The numbers are the steps of [tests_run.md](use-cases/tests_run.md).

```mermaid
sequenceDiagram
  participant CLI as Cli
  participant ST as TestRunningStage
  participant RD as TestSuiteReader
  participant B as TestProjectBuilder
  participant H as TestHostRunner
  participant SD as SessionDirectory
  CLI->>CLI: parse options into TestRunRequest
  CLI->>ST: Validate(request)
  ST->>RD: 1. Read(tests.json)
  RD-->>ST: TestSuite
  ST->>ST: 1. the test project exists, 2. TestSelection.Select, resolve the timeout
  ST-->>CLI: TestRunPlan
  CLI->>ST: Run(plan)
  ST->>SD: remove a working folder left by an earlier run (R33), store a given timeout
  ST->>B: 3. Build(.dotreplay/tests/)
  B-->>ST: BuiltTestSuite
  ST->>H: 3. List(built suite)
  H-->>ST: the testIds of the build
  loop each selected test in tests.json order, until a cancellation
    ST->>H: 3. Run(testId, timeout)
    H-->>ST: 4. HostOutcome
  end
  ST->>SD: 4. write results.json through ResultsUpdater, remove .dotreplay/running/
  ST-->>CLI: StageReport
  CLI->>SD: write Manifest
```

**Validation order.** `Validate` checks, in this order:

1. The directory named by `--run-dir` exists. Otherwise the stage reports `MISSING_TEST_SUITE` and writes nothing.
2. `tests.json` exists (1.a).
3. `tests.json` is valid (1.c).
4. The test project `.dotreplay/tests/DotReplay.GeneratedTests.csproj` exists, unless `tests.json` has no tests (1.a).
5. Every `--test` value is a `testId` of `tests.json` (2.a).

It then resolves the timeout: `--test-timeout`, else the stored timeout, else 10 s. When a check fails, `Validate` writes the top-level `error` of `results.json` through `ResultsUpdater`, keeps the earlier results, and throws a `StageError`.

**Running the tests.** `Run` builds the test project. If the build fails, every selected test gets an `error` result with the build errors, the other tests keep their results, and the stage ends with `TEST_BUILD_FAILED` (3.c), as the contract requires for tests that do not compile. Otherwise `Run` asks the test host, with the timeout, for the tests of the build (`List`). If `List` times out or crashes, the stage ends with `TEST_RUN_CRASHED` before any test ran (3.a). A selected test that the build lacks is reported with `INVALID_TEST_SUITE` (3.d). Then `Run` runs each selected test in its own test host process, one after another, in `tests.json` order. So a test that crashes or hangs its test host does not keep the other tests from running, and every selected test gets a fresh result, as the contract requires. `TestHostRunner` decides the outcome in this order:

| Outcome of the test host | Result of the test | The stage |
| --- | --- | --- |
| It wrote its result file, however the process ended afterwards. | `passed`, `failed` or `skipped`, as the test host reports | continues |
| The User cancelled before the process ended, and the process tree was killed if it still ran (\*.a). | none; the earlier result is kept | stops with `CANCELLED` |
| The timeout fired, and `TargetProcessRunner` killed the process tree (3.b). | `timeout`, fault `TEST_TIMEOUT` | continues |
| It ended in any other way, e.g. by a `StackOverflowException` or `Environment.Exit` in the Target method (3.e). | `error`, fault `TEST_CRASHED` | continues |

An empty Test suite is not built: the stage writes `results.json` with no results and reports `COMPLETE`. When tests timed out or crashed and nothing else went wrong, the `StageReport` is `PARTIAL` without an error code, so the exit code is `0`.

**Cancellation.** `Validate` is short and does not watch the cancellation. `Run` checks it at its start, before the build and before each test, and passes it to `TargetProcessRunner`, which kills the build or the test host. The results collected so far are written with the top-level `error`.

**Unexpected exceptions.** Any unexpected exception in the stage becomes `INTERNAL_ERROR`. An error that keeps no output (`FAILED`) writes the top-level `error` and keeps the earlier results, also when some tests already ran; their fresh results are dropped. The exception is `TEST_BUILD_FAILED`, which writes an `error` result for each selected test (see Running the tests). An error that the Cli raises outside the stage, i.e. `INVALID_ARGUMENTS` when `--run-dir` names an existing directory, or `INTERNAL_ERROR`, is passed to `TestRunningStage.Fail`, which writes `results.json` in the same way. So the Cli itself never writes `results.json`.

#### Interface design

```csharp
public sealed class TestRunningStage(
    TestProjectBuilder builder, TestHostRunner host, SessionDirectory session)
{
    public TestRunPlan Validate(TestRunRequest request);       // throws StageError
    public StageReport Run(TestRunPlan plan, CancellationToken cancellation);
        // returns COMPLETE or PARTIAL; throws StageError for an error that keeps no output
    public void Fail(string runDirectory, StageError error);
        // an error the Cli raises outside the stage: writes the top-level error of results.json
}

public sealed record TestRunRequest(
    string RunDirectory,
    IReadOnlyList<string> SelectedTests,                       // the --test values; empty: all tests
    TimeSpan? TestTimeout);                                    // null: not given

public sealed record TestSuite(IReadOnlyList<string> TestIds); // in tests.json order

public sealed record BuiltTestSuite(                           // in .dotreplay/build/
    string Assembly, string DepsFile, string RuntimeConfig);

public sealed class TestProjectBuilder(IProcessRunner runner)
{
    public BuiltTestSuite Build(string runDirectory, CancellationToken cancellation);
        // throws StageError(TEST_BUILD_FAILED); OperationCanceledException when cancelled
}

public sealed class TestHostRunner(IProcessRunner runner, string testHostPath)
{
    public HostOutcome<IReadOnlySet<string>> List(BuiltTestSuite suite, string resultFile,
                                                  TimeSpan timeout, CancellationToken cancellation);
    public HostOutcome<TestResult> Run(BuiltTestSuite suite, string testId, string resultFile,
                                       TimeSpan timeout, CancellationToken cancellation);
}

public abstract record HostOutcome<T>
{
    public sealed record Finished(T Value) : HostOutcome<T>;
    public sealed record Cancelled : HostOutcome<T>;
    public sealed record TimedOut : HostOutcome<T>;
    public sealed record Crashed(int ExitCode) : HostOutcome<T>;
}
```

`TestRunPlan` can only be created by `Validate`; it holds the Session directory, the `TestSuite`, the selected tests, the resolved timeout and whether it was given. The stage uses these `Core` types (see [Core](#core)):

- `SessionDirectory`. It reads `tests.json`, `results.json` and `.dotreplay/test-running.json`, and writes `results.json` and `.dotreplay/test-running.json` atomically.
- `TestsFile`, and `ResultsFile` with its `TestResult`s and their `TestStatus`.
- `StageError`, `StageReport` and `SessionFileException`.
- `IProcessRunner`, with its `ProcessLaunch` and `TargetRun`, and `InstrumentationException` when a process cannot start. Here the arguments of a `ProcessLaunch` are `build …` and `exec …`.

#### Class design

```mermaid
classDiagram
  class TestRunningStage {
    +Validate(request) TestRunPlan
    +Run(plan, cancellation) StageReport
    +Fail(runDirectory, error)
  }
  class TestSuiteReader {
    +Read(session)$ TestSuite
  }
  class TestSelection {
    +Select(suite, selected)$ IReadOnlyList~string~
  }
  class TestProjectBuilder {
    +Build(runDirectory, cancellation) BuiltTestSuite
  }
  class TestHostRunner {
    +List(suite, resultFile, timeout, cancellation) HostOutcome
    +Run(suite, testId, resultFile, timeout, cancellation) HostOutcome
  }
  class ResultsUpdater {
    +WithResults(earlier, suite, results, error)$ ResultsFile
    +WithError(earlier, error)$ ResultsFile
  }
  class IProcessRunner {
    <<interface>>
  }
  class HostProgram
  class XunitAdapter
  TestRunningStage --> TestSuiteReader
  TestRunningStage --> TestSelection
  TestRunningStage --> TestProjectBuilder
  TestRunningStage --> TestHostRunner
  TestRunningStage --> ResultsUpdater
  TestProjectBuilder --> IProcessRunner
  TestHostRunner --> IProcessRunner
  TestHostRunner ..> HostProgram : starts
  HostProgram --> XunitAdapter
```

| Class | Module | Responsibility |
| --- | --- | --- |
| `TestRunningStage` | Running | <ul><li>Validates in the order given under Flow, and resolves the timeout.</li><li>Removes a working folder left by an earlier run (R33); one that cannot be removed is `SESSION_DIRECTORY_ERROR`. Stores a given timeout in `.dotreplay/test-running.json`.</li><li>Builds the test project, checks that the build has every selected test, and runs the tests one by one. A build that lacks a selected test is `INVALID_TEST_SUITE`. The result file of `List` is `.dotreplay/running/list.json`, and that of the `n`-th selected test `.dotreplay/running/<n>.json`.</li><li>Maps each outcome as the table under Flow says, and reports `PARTIAL` when a test timed out or crashed.</li><li>Writes `results.json` through `ResultsUpdater`: the results, the `error` of a failure, and after `TEST_BUILD_FAILED` an `error` result for each selected test.</li></ul> |
| `TestSuiteReader` | Running | Reads `tests.json`; a missing file is `MISSING_TEST_SUITE`. Checks only what test running needs: `schemaVersion` 1, a `tests` array, and that every `testId` is present, unique (rule 5) and of the form `<test class>#<test method>`. A violation is `INVALID_TEST_SUITE`. |
| `TestSelection` | Running | Pure. Returns all tests when the List of selected tests is empty, and otherwise the selected tests in `tests.json` order, each once. A `--test` value selects only the `testId` equal to it, compared ordinally. Reports every `testId` that is not in `tests.json` at once (`INVALID_TEST_LIST`). |
| `TestProjectBuilder` | Running | Runs `dotnet build` on `.dotreplay/tests/DotReplay.GeneratedTests.csproj` through `IProcessRunner`, with no timeout, into `.dotreplay/build/`, with the intermediate files in `.dotreplay/build/obj/`. The build runs in `.dotreplay/tests/`, where the search for a `global.json` starts, and reads no `Directory.Build.rsp` (`-noAutoResponse`). It is quiet, uses no build server and no node reuse, so that no process outlives the stage, and logs its errors to `.dotreplay/running/build.log`. It builds on every run, so the tests run against the Target application's assembly as it is now, e.g. with the User's fix. A build that fails, also one that cannot start, e.g. without a .NET SDK, is `TEST_BUILD_FAILED`, with the error lines of the log, with the exit code when the log is empty, or with the text of the `InstrumentationException` when the build cannot start. A build whose `TargetRun` is `Cancelled` throws `OperationCanceledException`, whatever its exit code. |
| `TestHostRunner` | Running | Starts one test host process per call through `IProcessRunner`, with the timeout: `dotnet exec --runtimeconfig <runtimeconfig.json> --depsfile <deps.json> <testHostPath> list …` or `… run …`, in `.dotreplay/build/`, with absolute paths, because the test assembly changes the current directory. Each call gets its own result file, so that a killed process cannot leave a result for another test. Turns the `TargetRun` and the result file into a `HostOutcome`, in the order of the table under Flow; this part is pure. A test host that cannot start is `INTERNAL_ERROR`. |
| `ResultsUpdater` | Running | Pure. Edits `results.json` as read, and changes only `results` and `error`. `WithResults` writes one result per test of `tests.json` that has one, in `tests.json` order: the fresh result, else the earlier one (rule 6). It sets `error.message` to `"<CODE>: <message>"` when it is given an error, and removes `error` otherwise. After `TEST_BUILD_FAILED`, the stage gives it no error, because the fresh `error` results carry it. `WithError` keeps the earlier results as found and sets `error.message`. |

#### Test host

`DotReplay.TestHost.dll` runs inside the test host process, which loads the test assembly and, through it, the Target application. `TestHostRunner` starts it with the test project's `deps.json` and `runtimeconfig.json`, as `dotnet test` starts its own test host, so that the Target application's dependencies resolve as in the test project. It depends only on the .NET base class library and the xUnit runner library of the pinned xUnit version (`xunit.runner.utility` 2.9.2), which it loads from its own folder, never on `Core`, like the Recorder (see [Recorder runtime](#recorder-runtime)).

| Class | Responsibility |
| --- | --- |
| `HostProgram` | The entry point, with two modes. `list <test assembly> <file>` writes `{ "testIds": [ … ] }` with the `testId`s of all tests of the assembly. `run <test assembly> <testId> <file>` runs that one test and writes its result as one entry of `results.json`. It writes the file atomically and then ends with `Environment.Exit(0)`, also when the test failed, so that a thread the Target method left running does not keep the process alive. While the test runs, `Console.Out` and `Console.Error` go to `TextWriter.Null`, so that the Target application's output does not mix with DotReplay's. |
| `XunitAdapter` | Uses the runner API of the pinned xUnit version. It discovers the tests and names each one `<full name of the test class>#<test method>`. It runs the one test whose class and method match exactly, and maps xUnit's outcome: passed to `passed`; failed to `failed`, with `<exception type>: <message>` of the exception the test threw and xUnit's stack trace; skipped to `skipped`, with the skip reason. `durationMs` is xUnit's execution time. |

#### Output

**`results.json`:**

- One result per test of `tests.json` that has one, in `tests.json` order (rule 6). The tests that ran, and after `TEST_BUILD_FAILED` all selected tests, get fresh results; the other tests keep their earlier results (postcondition 2).
- A test's Trace is the `message` and `stackTrace` of its result: the exception and the stack where the test failed. Contract v1 has no other key for it. `stackTrace` is xUnit's, not shortened.
- The top-level `error` is `{ "message": "<CODE>: <message>" }` after an error that fails the test running as a whole, i.e. any error of the stage except `TEST_BUILD_FAILED`. It is removed after any other test running: one without an error, one with `TEST_TIMEOUT` or `TEST_CRASHED` faults, and one with `TEST_BUILD_FAILED` (postcondition 3).

| `status` | When | `durationMs` | `message` | `stackTrace` |
| --- | --- | --- | --- | --- |
| `passed` | the call returned | xUnit's | | |
| `failed` | the test threw, in the Target method or while rebuilding its values | xUnit's | `<exception type>: <message>` | xUnit's |
| `skipped` | the test is written `[Fact(Skip = reason)]` (see [Test Generation](#test-generation)) | | the reason | |
| `timeout` | fault `TEST_TIMEOUT` | the timeout | `TEST_TIMEOUT: Timed out after <n> s` | |
| `error` | fault `TEST_CRASHED`: the test host ended before the test finished | | `TEST_CRASHED: The test host ended with exit code <code> before the test finished.` | |
| `error` | `TEST_BUILD_FAILED`: the test project did not build | | `TEST_BUILD_FAILED: <message>`, the message of the error (see `TestProjectBuilder`) | |

**Backend-private files:**

- `.dotreplay/test-running.json`: `{ "testTimeoutSeconds": <n> }`, the last timeout given to a test running. It is a setting, not an output of a run: test generation keeps it, test running does not remove it at its end, and the analysis removes it with `.dotreplay/` (R33).
- `.dotreplay/running/`: the stage's working folder, with the result files of the test hosts and `build.log`. One left by an earlier run is removed before the build, and it is removed at the end, also after a failure (R33); if that fails, a warning is printed, and the next run removes it.
- `.dotreplay/build/`: the build output of the test project in `.dotreplay/tests/`, with its intermediate files in `obj/`. Only DotReplay uses it. It is not a working folder of the stage, and it is kept, so that the next build is incremental.

**Messages.**

- The stage prints one line per test with its status to the standard output, and at the end the number of tests per status.
- Each `TEST_TIMEOUT` and `TEST_CRASHED` is printed as a warning to the standard error output.
- The `PARTIAL` message of the Manifest gives the number of tests that timed out and of those that crashed, or, after `CANCELLED`, the number of selected tests that did not run.

**Write order.** Of the contract files, the stage writes only `results.json`: once, atomically, after the last test or the error (R28). The controller writes the Manifest last.

#### Failures

This section describes who raises each error and fault of [errors.md](errors.md) in the test running stage, and what each one writes. "Kept" means that `results.json` keeps the earlier results and gets the top-level `error`. When `--run-dir` does not exist, nothing is written. The exit codes are those of `run-tests` and `dotreplay [options]`; for the `record` command, see the exit codes under [Controller](#controller).

| Code | Raised by | Manifest | `results.json` | Exit code |
| --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | `Cli` → `TestRunningStage.Fail` | `FAILED`, if `--run-dir` names an existing directory | kept, if `--run-dir` names an existing directory | 1 |
| `MISSING_TEST_SUITE` | `TestSuiteReader`, `TestRunningStage` | `FAILED` | kept | 1 |
| `INVALID_TEST_SUITE` | `TestSuiteReader`, or `TestRunningStage` when the build lacks a selected test | `FAILED` | kept; the `error` lists the missing tests, if any | 1 |
| `INVALID_TEST_LIST` | `TestSelection` | `FAILED` | kept | 1 |
| `TEST_BUILD_FAILED` | `TestProjectBuilder` | `FAILED` | each selected test `error` with the build errors, the other results kept, no top-level `error` | 1 |
| `TEST_RUN_CRASHED` | `TestHostRunner` → `TestRunningStage`, when `List` crashes or times out | `FAILED` | kept | 1 |
| `CANCELLED` | `Cli` (Ctrl+C) → `TargetProcessRunner` or `TestRunningStage` | `PARTIAL` | the results so far and the top-level `error` | 130 |
| `SESSION_DIRECTORY_ERROR` | `SessionDirectory` | `FAILED`, if it can be written | kept, if it can be written | 1 |
| `INTERNAL_ERROR` | `TestRunningStage`, or `Cli` outside the stage through `TestRunningStage.Fail` | `FAILED` | kept | 1 |
| fault `TEST_TIMEOUT` | `TargetProcessRunner` → `TestHostRunner` | `PARTIAL` | the test as `timeout`, no top-level `error` | 0 |
| fault `TEST_CRASHED` | `TestHostRunner` | `PARTIAL` | the test as `error`, no top-level `error` | 0 |
| a test failed or was skipped (no error code) | `XunitAdapter` | `COMPLETE` | the result | 0 |

#### Limitations and open points

- **Start-up cost:** every test starts its own test host, by estimate about half a second (to be measured in M2), so a Test suite of 1000 tests runs for minutes.
- **Timeout:** it includes the start-up of the test host, so a test gets slightly less than the timeout. `List` has the same timeout, so a slow discovery ends with `TEST_RUN_CRASHED` (`FAILED`) before any test ran.
- **Static state:** in `run-tests`, every test starts with fresh static state; static state that was not captured has its initial value, not the value of the recorded run. In an IDE, the tests share one process, so their results can differ.
- **Top-level `error`:** the contract describes it as "no test has a fresh result", but after `CANCELLED` it stands next to the fresh results of the tests that ran (\*.a), so a front end shows it on those tests too.
- **Setup failures:** a test whose setup fails, e.g. because `ReplaySupport` cannot find a non-public field or method renamed since the analysis, is reported as `failed`, not as `error`.
- **Traces:** a Trace is only the message and the stack trace. The test's console output and the values at the failure are not kept.
- **Test host start-up:** running `DotReplay.TestHost.dll` with the test project's `deps.json` and `runtimeconfig.json` is to be verified in M2, in particular from which folder the assemblies of the deps file and the xUnit runner library resolve.
- **SDK and NuGet:** the stage needs the .NET 8 SDK, and the build needs network access or a local package cache (see the test generation limitations "NuGet" and "Build files above the Session directory").
- **Build time:** the build has no timeout; only the User's cancellation stops it.
- **Concurrent commands:** two commands that write the same Session directory at the same time are not supported.

### Controller

This section implements the [pipeline_run.md](use-cases/pipeline_run.md) use case. It also implements the parts of the stage use cases that happen outside a stage:

- reading the command ([analysis.md](use-cases/analysis.md) 1, 1.a, 1.a.a and 1.b; [test_generation.md](use-cases/test_generation.md) 1.c; [tests_run.md](use-cases/tests_run.md) 1.b);
- the User's cancellation (\*.a);
- an unexpected failure outside a stage (\*.c);
- the exit code ([tests_run.md](use-cases/tests_run.md) postcondition 4).

It also implements steps 1 and 6 of [target_description.md](use-cases/target_description.md), the `describe-target` command, and its exit codes; [Instrumentation](#instrumentation) carries out steps 2 to 5.

> **NOTE:** This section specifies how the `Cli` module is built. It covers R1, R2, R6, R9, R17, R18, R20, R23, R25, R26, R28 and R33. Contract v1 specifies the command lines of `record`, its form of the full run, of `run-tests` and of `describe-target`.
> 
> In the full run, the design reproduces the Calculator `manifest.json` of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay), with the `nextStep` key added.

#### Inputs

| Command | What it runs | Options | Run configuration |
| --- | --- | --- | --- |
| `dotreplay [options]` | The full run: the three stages in order | The options of [Analyses](#analyses), and `--max-argument-combinations`, `--generator` and `--test-timeout` | `--config` |
| `dotreplay record --request <file> --run-dir <dir>` | The full run, as the contract's `record` | `--request` and `--run-dir` only | the Record request |
| `dotreplay analyze [options]` | The analysis stage | The options of [Analyses](#analyses) | `--config` |
| `dotreplay generate-tests --run-dir <dir> [options]` | The test generation stage | The options of [Test Generation](#test-generation) | no |
| `dotreplay run-tests --run-dir <dir> [--test <testId>]… [--test-timeout <s>]` | The test running stage | The options of [Test Running](#test-running) | no |
| `dotreplay describe-target --file <file> --line <n> [--config <file> --configuration <name>] [--workspace-folder <dir>]` | No stage: the answer for the method at a line, a Target description or the contract's error document, from [Instrumentation](#instrumentation) | `--file`, `--line`, `--config`, `--configuration` and `--workspace-folder` only | the front end's recording configuration file, given by `--config` |
| `dotreplay --help` | Nothing: prints the usage and exits with `0` | `-h` or `--help` in the place of an option, except after `describe-target` | |

**Command line.**

- The first token selects `analyze`, `generate-tests`, `run-tests`, `record` or `describe-target`. A first token that is neither a command nor an option is an unknown command. Otherwise the command is the full run.
- Every other token is an option or the value that follows it. A value is the next token, taken as it is, even if it starts with `-`.
- An option is written `--name value` or `--name=value`, with the long names of the Inputs tables; only `-h` has a short form.
- A token in the place of an option that is not an option is reported by its position, not by its text, because it may be an application argument (R18).
- `--method`, `--strategy-option` and `--test` are repeatable. Any other option given twice keeps its last value.
- `--fields` is split at commas outside `<>`, `--args` at whitespace, and `--strategy-option` at its first `=`.
- Paths (`--assembly`, `--source`, `--output-dir`, `--run-dir`, `--strategy-assembly`, `--config`, `--request`, `--file`, `--workspace-folder`) are made absolute against the current directory.
- Defaults are those of the Inputs tables of the stages. `--test-timeout` has no default in the request; test running resolves it.

**Run configuration.** `--config <file>` names a JSON Run configuration, for the full run and `analyze` only. For `describe-target`, it names another file (see below).

- Its keys are the Run configuration keys of the Inputs tables of the three stages:
  - strings: `assembly`, `source`, `outputDir` and `generator`;
  - arrays of strings: `methods`, `fields` and `args`;
  - numbers: `timeoutSeconds`, `maxDepth`, `maxElements`, `maxStringLength`, `maxValues`, `maxCalls`, `maxArgumentCombinations` and `testTimeoutSeconds`;
  - `strategy`: a built-in Strategy name, or an object with an optional `assembly` (string), `type` (the type in that assembly, or a built-in name without `assembly`) and `options` (an object whose values are strings, numbers or booleans, passed on as text). An object with neither `type` nor `assembly` selects `record`.
- Relative paths in the file are resolved against the file's folder.
- A command uses the keys it needs and ignores the other known keys, so one file serves both `analyze` and the full run.
- Options on the command line override the file key by key:
  - A list on the command line replaces the file's list.
  - A Strategy selected on the command line (`--strategy` or `--strategy-assembly`) replaces the file's `strategy` as a whole.
  - `--strategy-option` values override the file's options of the same key.

**Record request (`record` command).** `--request` names the Record request, a JSON file of the contract's `request.schema.json`. `--run-dir` names the Session directory, which `dotreplay [options]` takes from `--output-dir`. `RecordRequestReader` reads the Record request into a `RecordRequestFile`, whose `RunConfiguration` `RequestBuilder` merges like that of a `--config` file:

- `schemaVersion` must be 1; `name`, `language`, `targets` and `baseDir` are required, `targets` must not be empty, and each target needs `signature` and `capture`, all with the JSON types of the schema (`INVALID_JSON`). Other keys outside the `dotnet` part are ignored, as the contract's versioning requires.
- `language` must be `dotnet`, the `language` of `run.json`, and `baseDir` an absolute path (`INVALID_ARGUMENTS`).
- `targets[i].signature` becomes the `i`-th Target method, so `run.json` lists the requested targets in the same order and with the same signature (rule 11). `displayName` and `name` are not used.
- A `capture` key is `arg:<position>`, with a non-negative integer, or `field:<full name>`, e.g. `field:Com.Example.Account.balance`; any other key is `INVALID_ARGUMENTS`. Every argument of a Target method is recorded anyway, because its tests need it, so an `arg:` key changes nothing, and its position is not checked against the parameters. The `field:` names of all targets become the fields, each once, in the order of their first appearance. They are bound as the [Analyses](#analyses) Inputs say, so a field requested for one target is also recorded for any other target that can read it.
- The `dotnet` part, the key named like `language`, holds the keys of the Run configuration above except `methods`, `fields` and `outputDir`, which are unknown keys there (`INVALID_JSON`); it is checked like a `--config` file. Its relative paths are resolved against `baseDir`. Without it, or without its `assembly`, the run lacks `--assembly` (`MISSING_REQUIRED_FIELDS`).
- The Target application runs in `baseDir`, the front end's workspace folder, not in the command's current directory.
- The `record` command takes no other option, and no `--config`.

**Session directory of the `record` command.** It is created if it does not exist. An existing one must be empty or hold `run.json` or `request.json`, i.e. be a Session directory, possibly of a cancelled run (`SessionDirectory.MayBeEmptied`). A directory that holds only `manifest.json`, DotReplay's own file, counts as empty. Otherwise, also when the directory cannot be read, the command fails with `INVALID_ARGUMENTS` and touches nothing, as the contract requires. The analysis then empties it and writes `request.json` first (see [Modules](#modules)). Like `--output-dir`, it must lie outside any repository and any SDK-style project folder (see [Analyses](#analyses) Inputs); the front end chooses it with `--run-dir`.

**Recording configuration file of `describe-target`.** `--config` names the front end's recording configuration file, `.vscode/auto-debugger.json`, not a Run configuration, and `--configuration` the `name` of a configuration in it. `RecordingConfigurationReader` reads only what `describe-target` needs:

- The file must be a JSON object, and its `configurations` an array of objects (`INVALID_JSON`). A configuration with the given `name` must be among them, and its `language` must be `dotnet` (`INVALID_ARGUMENTS`); the first one with that `name` is read.
- The configuration's `dotnet` part, if it has one, must be an object, and of it only `source` and `assembly`, the Run configuration keys, are read; they must be strings (`INVALID_JSON`). The part's other keys, `args` included, and the configuration's `targets` are not read. A configuration without a `dotnet` part has neither key.
- Relative paths are resolved against the parent of the folder that holds the file, as the contract requires.

`--workspace-folder`, the front end's workspace folder that the Target method goes into, is used only to propose `suggestedOptions` (see [Instrumentation](#instrumentation)); without it, the parent of the folder that holds `--config` is used, and without either nothing is proposed. The `describe-target` command takes no other option, so `-h` and `--help` after it are `INVALID_ARGUMENTS`, and its standard output keeps only JSON.

**Validation order.** All of it happens before any stage starts:

1. `CommandLineParser` checks the command line. An unknown command or option, a missing value, for `record` a missing `--request` or `--run-dir`, or for `describe-target` a missing `--file` or `--line`, or `--config` without `--configuration` or the reverse, is `INVALID_ARGUMENTS`.
2. `RunConfigurationReader` checks the `--config` file; for `record`, `RecordRequestReader` checks the Record request, and for `describe-target`, `RecordingConfigurationReader` the recording configuration file:
   - A `--config` or `--request` file that does not exist or cannot be read is `INVALID_ARGUMENTS`.
   - A file that is not valid JSON, is not an object, or has an unknown key or a value of the wrong JSON type is `INVALID_JSON`.
   - The other checks of a Record request and of a recording configuration file are listed above. A recording configuration file may have keys that DotReplay does not know.
3. `RequestBuilder` merges the command line and the file, and checks:
   - **The required options:** `--assembly`, at least one `--method` and `--output-dir` for `dotreplay [options]` and `analyze`, `--assembly` for `record`, and `--run-dir` for `generate-tests` and `run-tests`. They are checked after the merge, and every missing one is reported at once: with `MISSING_REQUIRED_FIELDS` when `--config` or a Record request was given, otherwise with `INVALID_ARGUMENTS`.
     
   - **The values, wherever they were given (`INVALID_ARGUMENTS`):**
     
     - a limit or timeout that is not a positive integer;
     - a Target method signature that `MethodSignature` cannot parse;
     - a field (`--fields`) that cannot be split at its last `.` outside `<>` into a type name that `TypeName` can parse and a non-empty name;
     - a `--strategy-option` without `=`;
     - a generator that `TestGenerators` of the Generation module does not list;
     - for `describe-target`, a `--line` that is not a positive integer;
     - a Session directory (`--output-dir`, or `--run-dir` of `record`) that is the folder of `--assembly` or lies inside it, comparing the full paths folder by folder, ignoring case.
     
     Only the keys that the command uses are checked.
     
4. For `record`, the `Controller` checks the Session directory, as above (`INVALID_ARGUMENTS`).

**Sensitive data (R18).** The application arguments live only in memory, in the `TargetApplication` of the `AnalysisRequest`. The Cli never writes them to a file or to the output, and no message of DotReplay's own contains them. An exception message of the Target application can: `trace.json` keeps it in the contract's `message` of an outcome, and `TARGET_CRASHED` may carry it (see Limitations). The Run configuration is only read. The `record` command also writes them: the analysis writes its Record request as `request.json`, as the contract requires, with the application arguments of its `dotnet.args` (see Limitations). `describe-target` does not read `dotnet.args`.

#### Components

```mermaid
flowchart LR
  subgraph CLI["Cli"]
    PROG["Program"]
    SIG["CancellationSignal"]
    FAC["StageFactory"]
    CTRL["Controller"]
    PARSE["CommandLineParser"]
    CONF["RunConfigurationReader"]
    RREQ["RecordRequestReader"]
    RCONF["RecordingConfigurationReader"]
    REQ["RequestBuilder"]
    INV["StageInvoker"]
    MAN["ManifestRecorder"]
    HINT["NextStepAdvisor"]
    EXIT["ExitCodes"]
    OUT["ConsoleReporter"]
  end
  AN["Analysis: AnalysisStage"]
  GEN["Generation: GenerationStage"]
  RUN["Running: TestRunningStage"]
  INS["Instrumentation"]
  CORE["Core: SessionDirectory, Manifest model, StageReport, StageError"]
  PROG --> SIG
  PROG --> FAC
  PROG --> CTRL
  CTRL --> PARSE
  CTRL --> CONF
  CTRL --> RREQ
  CTRL --> RCONF
  CTRL --> REQ
  CTRL --> INV
  CTRL --> MAN
  CTRL --> HINT
  CTRL --> EXIT
  CTRL --> OUT
  CTRL --> FAC
  FAC --> AN
  FAC --> GEN
  FAC --> RUN
  FAC -- "constructs" --> INS
  CTRL -- "ITargetDescriber" --> INS
  INV --> AN
  INV --> GEN
  INV --> RUN
  CLI --> CORE
```

`Cli` is the composition root.

- It references the three stage modules and `Core`. It references `Instrumentation` only to construct `InstrumentationService`, `TargetProcessRunner` and `TargetDescriber` (see [Structure](#structure)).
- `StageFactory` creates only the stages that a command calls. So `run-tests` never loads the recording instrumentation, as the contract requires, nor Roslyn. `describe-target` creates no stage, and its `TargetDescriber` uses neither the weaver nor the Recorder, as the contract requires.
- Through `Core`, the Cli reads `manifest.json`, `counts.tests` of `run.json` and `results.json`, and, for `record`, whether the Session directory may be emptied. In the Session directory it writes, and removes, only `manifest.json`.

#### Flow

One stage call. Step 1 is that of the stage's use case, or of [pipeline_run.md](use-cases/pipeline_run.md) in a full run.

```mermaid
sequenceDiagram
  participant P as Program
  participant C as Controller
  participant ST as Stage
  participant M as ManifestRecorder
  P->>C: Execute(args, the two tokens of CancellationSignal)
  C->>C: 1. CommandLineParser, RunConfigurationReader or RecordRequestReader, RequestBuilder, then for record check the Session directory
  C->>M: generate-tests only: ReadAnalysisEntry
  C->>M: Remove(stage): the entries that its output replaces
  C->>ST: StageInvoker: Validate(request), then Run(plan, first token)
  ST-->>C: StageReport
  C->>M: Record(stage, report)
  C-->>P: ExitCodes.For(command, stage, report)
```

The `describe-target` command, with the steps of [target_description.md](use-cases/target_description.md):

```mermaid
sequenceDiagram
  participant P as Program
  participant C as Controller
  participant D as TargetDescriber
  P->>C: Execute(args, the two tokens of CancellationSignal)
  C->>C: 1. CommandLineParser, RecordingConfigurationReader, RequestBuilder
  C->>D: 2. to 5. Describe(request, first token)
  D-->>C: TargetDescriptionResult
  C->>C: 6. write the Target description or the contract's error document to the standard output
  C-->>P: ExitCodes.For(result)
```

It writes no file and no Manifest, and its standard output holds only the JSON document. Its other errors, the configuration errors included, end with exit code `2`, and `CANCELLED` with `130`, because the contract reserves `1` for the contract's error document (see Output).

The full run, with the steps of [pipeline_run.md](use-cases/pipeline_run.md):

```mermaid
sequenceDiagram
  participant C as Controller
  participant AN as AnalysisStage
  participant GEN as GenerationStage
  participant RUN as TestRunningStage
  participant M as ManifestRecorder
  participant SD as SessionDirectory
  C->>C: 1. parse the command line and the Run configuration or Record request into Command.FullRun
  C->>M: Remove(analysis)
  C->>AN: 2. Validate(request), Run(plan)
  AN-->>C: StageReport
  C->>M: Record(analysis)
  Note over C: stop after FAILED (2.a), go on after PARTIAL (2.b), also after CANCELLED, with the second token
  C->>M: ReadAnalysisEntry, Remove(testGeneration)
  C->>GEN: 3. Validate(request with the analysis entry), Run(plan)
  GEN-->>C: StageReport
  C->>M: Record(testGeneration)
  Note over C: stop after FAILED (3.a) or CANCELLED (*.a), go on after PARTIAL (3.b)
  C->>RUN: 4. Validate(request with all tests), Run(plan)
  RUN-->>C: StageReport
  C->>M: Record(testRunning)
  C->>SD: 5. if test running ran: read counts.tests of run.json, and results.json
  C->>C: NextStepAdvisor.Advise, ConsoleReporter prints the hint
  C->>M: WriteNextStep(hint)
```

**Configuration errors** (1.a.a, 1.b, 1.c.a) end the command before any stage starts, with exit code `1`, or `2` under `describe-target`. Nothing in the Session directory is written or removed. The one exception is `INVALID_ARGUMENTS` of `run-tests` when the last `--run-dir` names an existing directory. There, the controller passes the error to `TestRunningStage.Fail` and records the test running as `FAILED`, as [Test Running](#test-running) requires.

**Requests.**

- Test generation gets the Manifest's analysis entry through `ManifestRecorder.ReadAnalysisEntry`, in `generate-tests` and in the full run alike (see [Test Generation](#test-generation)).
- The full run passes its Session directory, `--output-dir` or `--run-dir` of `record`, as the `RunDirectory` of test generation and test running, and runs all tests.

**Stopping rule.**

- The full run stops after a stage whose report is `FAILED` (2.a, 3.a, \*.b, \*.c), or after a test generation with the code `CANCELLED` (\*.a).
- It goes on after any other `PARTIAL` (2.b, 3.b), also after an analysis with the code `CANCELLED` (2.b). `TEST_CRASHED` (4.a) and `TEST_TIMEOUT` (4.b) end the last stage anyway.
- The full run decides what to run only from the stage reports, never from the content of the outputs.
- A Manifest that cannot be written is only a warning (see `ManifestRecorder`), so it changes neither the stopping rule nor the exit code.
- After the last stage that ran, also after a stop, it writes the next-step hint (step 5).

**Cancellation** (2.b, \*.a).

- `CancellationSignal` keeps the process alive at every Ctrl+C. The first one cancels its `First` token, the second one its `Second` token; later ones change nothing.
- The controller never checks a token itself. It passes `First` to every stage, except that the full run passes `Second` to the stages after an analysis that reported `CANCELLED`. So the full run goes on with the calls recorded so far (2.b), and a second Ctrl+C stops it (\*.a).
- A cancelled token reaches the stage that runs, or the next one called, and that stage ends with `CANCELLED`, so the Manifest names it. The exceptions are the limitation "Ctrl+C in child processes", and a Ctrl+C during the final writes of a stage, i.e. after its last check of the cancellation: it ends the next stage called with `CANCELLED`, and no stage if there is none.

**Unexpected exceptions** (\*.c) become `INTERNAL_ERROR`. What is written depends on when the exception occurs:

- **Before the request is built:** the error is handled like `INVALID_ARGUMENTS` of `run-tests`.
  - `CommandLineParser.FindSessionDirectory` finds the last `--run-dir` on the command line, or `--output-dir` for `analyze` and `dotreplay [options]`. For `record` it finds none, so that nothing is written into a directory that was not checked, nor for `describe-target`, which writes no file.
  - If it names an existing directory, the error goes to the stage's `Fail` (test generation, test running), and the stage is recorded as `FAILED`. For `analyze` and the full run, only the analysis entry is recorded.
  - Otherwise the error is only printed.
- **From the request until the stage's entry is recorded**, in the Cli or escaping from the stage that the controller is about to call or has called:
  - `StageInvoker` passes the error to the stage's `Fail` (test generation and test running), and the stage is recorded as `FAILED`.
  - The analysis stage has no `Fail`, so for it only the Manifest is written (see [Analyses](#analyses)).
  - Under `record`, an exception before the check of its Session directory has passed is only printed.
- **After the last entry, while the hint is made:** the error is printed, the Manifest keeps its entries, and the exit code is that of the last stage.

**Write order.** Each stage writes its own files. The controller then writes the stage's Manifest entry, and the full run writes the hint last (R28). Every write of `manifest.json` is atomic.

#### Interface design

```csharp
public sealed class Controller(
    StageFactory stages, RunConfigurationReader configuration, RecordRequestReader request,
    RecordingConfigurationReader recording,
    ManifestRecorder manifest, ConsoleReporter console, string currentDirectory)
{
    public int Execute(IReadOnlyList<string> args, CancellationToken first, CancellationToken second);  // returns the exit code
}

public sealed record CommandLine(
    CommandName Name,                                    // FullRun, Record, Analyze, GenerateTests, RunTests, DescribeTarget or Help
    IReadOnlyList<KeyValuePair<string, string>> Options); // long option names and their values, in order

public sealed record RunConfiguration(                   // one property per key; null: the key is absent
    string? Assembly, IReadOnlyList<string>? Methods, IReadOnlyList<string>? Fields,
    IReadOnlyList<string>? Args, string? Source, string? OutputDir,
    StrategySelection? Strategy, string? Generator,
    IReadOnlyDictionary<string, decimal> Numbers);       // timeoutSeconds, maxDepth, …, as written
                                                         // paths are absolute, against the file's folder or baseDir

public sealed record RecordRequestFile(                  // what RecordRequestReader read
    RunConfiguration Configuration,                      // from targets and the dotnet part
    string BaseDirectory,                                // baseDir: the folder the Target application runs in
    byte[] Content);                                     // the file as read, written as request.json

public sealed record RecordingConfiguration(             // what RecordingConfigurationReader read of one configuration
    string? Source, string? Assembly);                   // of its dotnet part, absolute; null: the key is absent

public abstract record Command
{
    public sealed record FullRun(AnalysisRequest Analysis, int MaxArgumentCombinations,
                                 string Generator, TimeSpan? TestTimeout) : Command;   // also record: its Analysis has a RecordRequest
    public sealed record Analyze(AnalysisRequest Request) : Command;
    public sealed record GenerateTests(string RunDirectory, int MaxArgumentCombinations,
                                       string Generator) : Command;     // the Controller adds the analysis entry
    public sealed record RunTests(TestRunRequest Request) : Command;
    public sealed record DescribeTarget(TargetDescriptionRequest Request) : Command;
    public sealed record Help : Command;
}

public static class StageInvoker
{
    public static StageReport Invoke<TPlan>(Func<TPlan> validate, Func<TPlan, StageReport> run,
                                            Action<StageError>? fail);
        // StageError: CANCELLED -> PARTIAL, any other code -> FAILED;
        // any other exception -> INTERNAL_ERROR, passed to fail, then FAILED
}

public sealed class ManifestRecorder(TimeProvider clock, ConsoleReporter console)
{
    public void Record(SessionDirectory session, StageName stage, StageReport report);
        // sets the stage's entry and removes nextStep; for the analysis, starts a new Manifest;
        // writes nothing if the directory does not exist; a failed write is a warning
    public void Remove(SessionDirectory session, StageName stage);
        // before the stage's Validate or Fail: the entries its output replaces; a failure is a warning
    public void WriteNextStep(SessionDirectory session, string hint);   // a failed write is a warning
    public StageReport? ReadAnalysisEntry(SessionDirectory session);
        // null: no Manifest, no entry, or an unreadable Manifest (with a warning)
}
```

The analysis request, which [Analyses](#analyses) names but does not define, lives in the Analysis module:

```csharp
public sealed record AnalysisRequest(
    TargetApplication Application,             // --assembly, --args (memory only, R18), --source, current directory or baseDir of record
    IReadOnlyList<MethodSignature> Methods,    // --method, in the order given: targetId = position
    IReadOnlyList<string> Fields,              // --fields
    string OutputDirectory,                    // --output-dir, or --run-dir of record
    StrategySelection Strategy,
    TimeSpan Timeout,                          // --timeout
    RecordingSettings Settings,                // the value limits and --max-calls
    byte[]? RecordRequest);                    // record: the Record request as read, for request.json; null otherwise

public sealed record StrategySelection(        // the input of StrategyLoader.Load
    string? Name,                              // a built-in name, or the type in Assembly;
                                               // null only with Assembly: its only Strategy
    string? Assembly,                          // --strategy-assembly; null: built in
    StrategyOptions Options);                  // --strategy-option, as text
```

The controller calls the stages only through the methods that [Analyses](#analyses), [Test Generation](#test-generation) and [Test Running](#test-running) define: `Validate`, `Run` and `Fail`. The Cli uses these `Core` types (see [Core](#core)):

- `SessionDirectory`. It reads and writes `manifest.json`, reads `counts.tests` of `run.json` and reads `results.json`.
- `ManifestFile` and `ManifestEntry`, for `manifest.json`.
- `StageName`, whose members are the keys of the Manifest's `stages`.
- `StageReport`, `StageStatus`, `StageError` and `ErrorCode`.
- `MethodSignature`, `TypeName`, `TargetApplication`, `RecordingSettings`, `ValueLimits` and `StrategyOptions`.
- `ITargetDescriber`, with `TargetDescriptionRequest` and `TargetDescriptionResult`, and `ContractJson`, which writes the result.
- `RunFile` and `ResultsFile`, and `SessionFileException` for a file it cannot read.

#### Class design

```mermaid
classDiagram
  class Controller {
    +Execute(args, first, second) int
  }
  class CommandLineParser {
    +Parse(args)$ CommandLine
    +FindSessionDirectory(args)$ string
  }
  class RunConfigurationReader {
    +Read(path) RunConfiguration
  }
  class RecordRequestReader {
    +Read(path) RecordRequestFile
  }
  class RecordingConfigurationReader {
    +Read(path, name) RecordingConfiguration
  }
  class RequestBuilder {
    +Build(commandLine, configuration, request, recording, generators, currentDirectory)$ Command
  }
  class StageInvoker {
    +Invoke(validate, run, fail)$ StageReport
  }
  class ManifestRecorder {
    +Record(session, stage, report)
    +Remove(session, stage)
    +WriteNextStep(session, hint)
    +ReadAnalysisEntry(session) StageReport
  }
  class NextStepAdvisor {
    +Advise(reports, testCount, results, runDirectory)$ string
  }
  class ExitCodes {
    +For(command, stage, report)$ int
    +For(result)$ int
  }
  class StageFactory {
    +Analysis(session) AnalysisStage
    +Generation(session) GenerationStage
    +Running(session) TestRunningStage
    +Describer() ITargetDescriber
    +GeneratorNames IReadOnlySet~string~
  }
  class CancellationSignal {
    +First CancellationToken
    +Second CancellationToken
  }
  class ConsoleReporter
  class Program
  Program --> CancellationSignal
  Program --> StageFactory
  Program --> Controller
  Controller --> CommandLineParser
  Controller --> RunConfigurationReader
  Controller --> RecordRequestReader
  Controller --> RecordingConfigurationReader
  Controller --> RequestBuilder
  Controller --> StageFactory
  Controller --> StageInvoker
  Controller --> ManifestRecorder
  Controller --> NextStepAdvisor
  Controller --> ExitCodes
  Controller --> ConsoleReporter
  ManifestRecorder --> ConsoleReporter
```

All classes are in the `Cli` module.

| Class | Responsibility |
| --- | --- |
| `Program` | The entry point. It creates: <ul><li>`CancellationSignal` and `ConsoleReporter`;</li><li>`RunConfigurationReader`, `RecordRequestReader` and `RecordingConfigurationReader`;</li><li>`ManifestRecorder`, with `TimeProvider.System`;</li><li>`StageFactory`;</li><li>`Controller`, with `Environment.CurrentDirectory`.</li></ul> It then calls `Execute` and returns its exit code. |
| `CancellationSignal` | Handles `Console.CancelKeyPress`. It sets `Cancel` at every Ctrl+C, so that the process keeps running. The first Ctrl+C cancels its `First` token, the second its `Second` token; later ones change nothing. |
| `StageFactory` | Creates a stage with its collaborators for one `SessionDirectory`, only when the controller asks for it. It creates one `TargetProcessRunner`, and an `InstrumentationService` on it only for the analysis: <ul><li>`AnalysisStage`, with that `InstrumentationService`, `StrategyLoader` and `TimeProvider.System`;</li><li>`GenerationStage`, with `TargetResolver`, the generators of `TestGenerators.Selectable` and `CompileChecker`;</li><li>`TestRunningStage`, with `TestProjectBuilder` and `TestHostRunner` on that `TargetProcessRunner`, and the path of `DotReplay.TestHost.dll` next to the Cli.</li></ul> It also creates a `TargetDescriber`, only for `describe-target`, and gives the generator names, `TestGenerators.Names`, for `RequestBuilder`. |
| `CommandLineParser` | Pure. Splits the arguments into a `CommandLine`, with the syntax and the options under Inputs (`INVALID_ARGUMENTS`). `FindSessionDirectory` returns the last `--run-dir`, or `--output-dir` for `analyze` and `dotreplay [options]`, and none for `record` and `describe-target`, even when other arguments are invalid. |
| `RunConfigurationReader` | Reads the `--config` file and checks: <ul><li>its JSON syntax;</li><li>that it is an object;</li><li>the keys and their JSON types (`INVALID_JSON`).</li></ul> It returns a `RunConfiguration`, with paths made absolute against the file's folder; numbers are kept as written, for `RequestBuilder` to check. A missing or unreadable file is `INVALID_ARGUMENTS`. |
| `RecordRequestReader` | Reads the Record request of `record` and checks it as the Inputs say (`INVALID_JSON`, `INVALID_ARGUMENTS`). It returns a `RecordRequestFile`: a `RunConfiguration` with the signatures as `Methods`, the `field:` names as `Fields` and the keys of the `dotnet` part, with paths made absolute against `baseDir`; `baseDir`; and the bytes it read. A missing or unreadable file is `INVALID_ARGUMENTS`. |
| `RecordingConfigurationReader` | Reads the front end's recording configuration file of `describe-target` and checks it as the Inputs say (`INVALID_JSON`, `INVALID_ARGUMENTS`). It returns the `RecordingConfiguration` of the named configuration, with paths made absolute against the parent of the folder that holds the file. A missing or unreadable file is `INVALID_ARGUMENTS`. |
| `RequestBuilder` | Pure. Merges the command line over the Run configuration, applies the defaults, checks the required options and the values as listed under Inputs, and builds the `Command` with its request. For `record`, it takes the Run configuration from the `RecordRequestFile`, the Session directory from `--run-dir`, the Target application's working folder from `baseDir`, and sets `RecordRequest` to the bytes read. For `describe-target`, it checks `--line` and builds a `TargetDescriptionRequest` from the command line and the `RecordingConfiguration`, with the front end's workspace folder from `--workspace-folder`, else the parent of the folder that holds `--config`. |
| `Controller` | Runs one command as the Flow describes: <ul><li>for `record`, checks its Session directory as the Inputs say, before any stage;</li><li>for `describe-target`, calls `ITargetDescriber` and writes its result with `ContractJson.Files` as one JSON document, UTF-8 without BOM, to the raw standard output stream, whatever the console's code page; an `InstrumentationException` of `Describe` is `INVALID_ARGUMENTS`;</li><li>gets the stages from `StageFactory` and calls them through `StageInvoker`;</li><li>records each report with `ManifestRecorder`;</li><li>in the full run, stops by the stopping rule and writes the hint;</li><li>prints the errors with `ConsoleReporter`;</li><li>returns the exit code from `ExitCodes`.</li></ul> It never writes `run.json`, `results.json` or any other file a stage owns. |
| `StageInvoker` | Calls `Validate`, then `Run`, and turns their result into a `StageReport`: <ul><li>a returned report stays as it is;</li><li>a `StageError` with `CANCELLED` becomes `PARTIAL`;</li><li>a `StageError` with any other code becomes `FAILED`;</li><li>any other exception becomes `INTERNAL_ERROR`, which it passes to the stage's `Fail` when there is one. If `Fail` throws, the exception is dropped.</li></ul> |
| `ManifestRecorder` | Writes the Manifest through `SessionDirectory`, only into a Session directory that exists. <ul><li>`Record` sets the stage's entry from the report, with `completedAt` from the clock. It removes `nextStep`, which the stage's output made stale.</li><li>`Remove` runs right before the controller calls a stage's `Validate` or `Fail`, and removes the entries that the stage's output replaces (R33): the whole Manifest before the analysis; the entries of test generation and test running, and `nextStep`, before test generation; nothing before test running, which writes `results.json` only at its end. A removal that fails is a warning, like a failed write.</li><li>For the analysis, `Record` starts a new Manifest, because the analysis normally replaces every earlier output (R33).</li><li>An unreadable `manifest.json` is replaced by a new one, with a warning.</li><li>A write that fails is a warning, not an error. So it changes neither the stage's status nor the exit code; the contract's `run-tests` must end with `0` when the tests ran.</li></ul> |
| `NextStepAdvisor` | Pure. Builds the next-step hint from the reports of the full run, `counts.tests` of `run.json` and `results.json`, as the table under Output says. |
| `ExitCodes` | Pure. Maps the command, and the last stage that ran with its report, to the exit code: `130` for `CANCELLED`; `1` for `FAILED`; `0` otherwise, also for `PARTIAL`. For `record`, a test running that ends with neither `CANCELLED` nor `SESSION_DIRECTORY_ERROR` gives `0` whatever its report, because the contract reports the failures of test execution in `results.json` only (rule 8). A configuration error and an `INTERNAL_ERROR` before the request is built are `1`, and `--help` is `0`. For `describe-target`, `For(result)` gives `0` for a Target description and `1` for the contract's error document; its other errors give `2`, and `CANCELLED` `130`. |
| `ConsoleReporter` | Writes the lines of the controller under Output: progress to the standard output, except under `describe-target`, errors and warnings to the standard error output. It never writes the application arguments. |

#### Output

**`manifest.json`** (the Manifest), a DotReplay addition to the Session directory:

```json
{
  "schemaVersion": 1,
  "stages": {
    "analysis": { "status": "PARTIAL", "code": "TIMEOUT", "message": "The Target application ran longer than 300 s.", "completedAt": "2026-01-01T00:00:00Z" },
    "testGeneration": { "status": "COMPLETE", "completedAt": "2026-01-01T00:00:00Z" },
    "testRunning": { "status": "COMPLETE", "completedAt": "2026-01-01T00:00:00Z" }
  },
  "nextStep": "The Test suite is based on incomplete values (TIMEOUT: …). All 9 tests passed. Validate the bug fix, …"
}
```

- `stages` has one entry per stage that ran. An entry is replaced when its stage runs again, and removed by the controller as [Modules](#modules) says (R33).
- `status` is `COMPLETE`, `PARTIAL` or `FAILED`.
- `code` and `message` are the report's, also for a `PARTIAL` with a code; test generation needs them (see [Test Generation](#test-generation)). A `PARTIAL` without a code (a limit) has only `message`.
- `completedAt` is the time the stage's entry was written, in UTC, to the second.
- `nextStep` is the next-step hint of the last full run, a text for the User. Any later stage that runs removes it.

**Next-step hint** (step 5). The first matching row gives the text.

- When the analysis was `PARTIAL` (2.b), the hint starts by saying that the Test suite is based on incomplete values. It gives the analysis's code, if any, and message.
- The first three rows need no file. For the later rows, `NextStepAdvisor` reads `counts.tests` of `run.json` and `results.json`. If one of them cannot be read, the hint tells the User to inspect `results.json`.

| Case | The hint tells the User to | Flow |
| --- | --- | --- |
| Test generation or test running reported `CANCELLED` | start the full run again, because the run was cancelled | \*.a |
| The analysis or test generation is `FAILED` | fix the input named by the error code and start the full run again | 2.a, 3.a |
| Test running is `FAILED` | fix the problem named by the error code and run `dotreplay run-tests --run-dir <dir>` again, or start a new full run if a Target method changed | 4.c |
| `counts.tests` is 0 | choose other Target methods, because no Target method was called | 5 |
| Some tests have status `failed`, `timeout` or `error` | inspect their Argument values, fix the bug and rerun them with `dotreplay run-tests --run-dir <dir> --test <testId>`. The first 10 are listed, with their number | 5, 4.a, 4.b |
| Every test has status `skipped` | read the skip reasons in the test code, because no test ran | 5 |
| Otherwise: at least one test passed and none failed | validate the bug fix, or choose other Target methods and start a new full run if the bug was not reproduced. Skipped tests are counted | 5 |

**Standard output and error.** Neither is part of the contract, and no client parses them, except the standard output of `describe-target`.

- Standard output: a line when each stage starts and one with its status when it ends. At the end of a full run, `Next step: <hint>`. The stages add their own lines. Under `describe-target`, only its JSON document, as the contract requires.
- Standard error: every error as `Error: <CODE>: <message>`, also the code of a `PARTIAL` report; warnings as `Warning: <message>`.
- After a configuration error, the line `Run 'dotreplay --help' for usage.` on the standard error output.

**Exit codes**, as [errors.md](errors.md) defines them:

| Exit code | When |
| --- | --- |
| `0` | `--help`, or the last stage that ran is `COMPLETE` or `PARTIAL`, except as below; for `record`, also a `FAILED` test running, except with `SESSION_DIRECTORY_ERROR` (rule 8); for `describe-target`, a Target description |
| `1` | a configuration error, an `INTERNAL_ERROR` before the request is built, or a `FAILED` stage, except as above for `record`; for `describe-target`, only the contract's error document |
| `2` | `describe-target`: any error other than `CANCELLED`, configuration errors included |
| `130` | `CANCELLED` |

#### Failures

This section describes who raises each error of [errors.md](errors.md) in the controller, and what each one writes. The errors of a stage are in that stage's Failures table; the controller records them in the Manifest and maps them to the exit code as above.

| Code | Raised by | Manifest | Session directory | Exit code |
| --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | `CommandLineParser`, `RunConfigurationReader`, `RecordRequestReader`, `RequestBuilder`, and `Controller` for the Session directory of `record` | not written | not changed | 1 |
| `INVALID_ARGUMENTS` of `run-tests` whose `--run-dir` names an existing directory | the same → `TestRunningStage.Fail` | test running `FAILED` | the top-level `error` of `results.json`; earlier results kept | 1 |
| `INVALID_JSON` | `RunConfigurationReader`, `RecordRequestReader` | not written | not changed | 1 |
| `MISSING_REQUIRED_FIELDS` | `RequestBuilder` | not written | not changed | 1 |
| `INVALID_ARGUMENTS`, `INVALID_JSON` of `describe-target` | `CommandLineParser`, `RecordingConfigurationReader`, `RequestBuilder`, and `Controller` when `--file` cannot be read | not written | not changed | 2 |
| `NO_TARGET_METHOD`, `UNSUPPORTED_TARGET_METHOD`, `UNRESOLVED_TYPE` | `TargetDescriber`, as the contract's error document | not written | not changed | 1 |
| `CANCELLED` | `CancellationSignal` → the stage, or `TargetDescriber` | the stage `PARTIAL`; none under `describe-target` | as the stage's Failures table says | 130, unless the full run goes on after a cancelled analysis |
| `INTERNAL_ERROR` before the request is built | `Controller` → the stage's `Fail` | the stage `FAILED`, if `FindSessionDirectory` names an existing directory (never for `record`) | as the stage's Failures table says for `INTERNAL_ERROR`, if that directory exists | 1 |
| `INTERNAL_ERROR` from the request until the stage's entry | `Controller`, `StageInvoker` → the stage's `Fail` | the stage `FAILED` (under `record`, only after its Session directory passed the check) | as the stage's Failures table says for `INTERNAL_ERROR` | 1, except for a test running under `record` (see above) |
| `INTERNAL_ERROR` while the hint is made | `Controller` | entries kept, no `nextStep` | not changed | the last stage's |
| `INTERNAL_ERROR` of `describe-target` | `Controller` | not written | not changed | 2 |
| a Manifest that cannot be written or cleaned (a warning, no error code) | `ManifestRecorder` | not written, or stale entries kept | the stage's files as it wrote them | the stage's |

#### Limitations and open points

- **Cancellation:** only Ctrl+C is caught. A client that ends the process from outside gets no `CANCELLED` and no Manifest entry. The next run removes the working folders (R33), and every contract file is still whole, because it is written atomically. But a Target application, test host or build that DotReplay started keeps running and holds its files, and test running loses every fresh result, because it writes `results.json` only at its end. Killing a process tree, also at a timeout, can leave processes running (see "Process tree" under [Instrumentation](#limitations-and-open-points-4)). The front end cancels `record` this way, by stopping its process group, which may also end the processes DotReplay started; the next `record` into that directory empties it.
- **Stuck stage:** a stage that does not end after its cancellation can only be killed from outside; a later Ctrl+C does not stop it.
- **Ctrl+C in child processes:** the console also delivers Ctrl+C to the Target application, the test host and `dotnet build`. They may end on their own before DotReplay's handler has run, so test running can end with `TEST_BUILD_FAILED` instead of `CANCELLED`, or report the test that runs as `TEST_CRASHED`. The analysis ends with `CANCELLED` unless its Strategy throws another exception, because it checks the cancellation again before its final writes. How the child processes react is not specified.
- **Manifest write:** a Manifest that cannot be written or cleaned is only a warning with no error code, an exception to R26, so the stage's output stands without its entry, against R28, or beside stale entries, against R33.
- **Next-step hint:** it is English text for the User, so a front end cannot act on it without parsing it. It lists at most 10 tests.
- **Empty Test suite:** a Test suite left empty because `TEST_COMPILE_ERROR` removed every test, or because the analysis was cancelled before the Target application ran (a Ctrl+C during its validation), also gets the hint that no Target method was called. [pipeline_run.md](use-cases/pipeline_run.md) step 5 does not tell these cases apart.
- **Hint only after a full run:** `analyze`, `generate-tests` and `run-tests` write no hint, so R6 is met only by the full run.
- **Arguments with spaces:** `--args` is split at whitespace, so such an argument can be given only in the Run configuration.
- **Application arguments in `request.json` (R18):** the `record` command writes the Record request as it is, as the contract requires, so the application arguments of its `dotnet.args` are written to the Session directory, against R18. The front end already keeps them in its own configuration file.
- **Application arguments in messages (R18):** an exception message of the Target application, which `trace.json` keeps and `TARGET_CRASHED` may carry, can contain an application argument; DotReplay's own messages never do.
- **Exit code of `record`:** it is `0` after a `FAILED` test running, e.g. `TEST_BUILD_FAILED`, as rule 8 requires, while `dotreplay [options]` ends with `1`; `results.json` and the next-step hint report the failure. Only `SESSION_DIRECTORY_ERROR`, after which `results.json` may hold no reason, still ends with `1`.
- **`INTERNAL_ERROR` before the analysis runs:** its cleanup (R33) has not run, so the files of an earlier run stay beside a new Manifest that records only the analysis as `FAILED`, against [pipeline_run.md](use-cases/pipeline_run.md) postcondition 1.
- **Session directory of an early `INTERNAL_ERROR`:** before the request is built, the Session directory is looked up only on the command line. One given only in the Run configuration gets no Manifest entry.
- **Concurrent commands:** two commands on the same Session directory are not supported (see [Test Running](#test-running)).

### Instrumentation

> **NOTE:** This section specifies how the `Instrumentation` module is built. It covers the parts of R1–R3, R5, R7, R13, R16–R19, R21, R26, R27 and R29 that `Instrumentation` provides: it resolves the Target methods in the Target application, weaves a copy of the application, runs it with a timeout and reads its recording, and it runs the processes of test running. For the `describe-target` command, it also finds and describes the method at a line of the source ([target_description.md](use-cases/target_description.md), R1, R9, R16). The analysis stage and its Strategy use it through `IInstrumentation`, the test running stage through `IProcessRunner`, and the `Cli` through `ITargetDescriber`, all specified under [Core](#core); only the `Cli` constructs it (see [Structure](#structure)). The design builds on the Mono.Cecil experiment in [`demo/feasibility_experiment_mono_cecil/`](../demo/feasibility_experiment_mono_cecil).

`Instrumentation` references `Core`, Mono.Cecil 0.11.6, the version of the experiment, and, for `TargetDescriber` only, Roslyn (`Microsoft.CodeAnalysis.CSharp`, the same version as [Test Generation](#test-generation)). Only `InstrumentationService`, `TargetProcessRunner` and `TargetDescriber` are public. The Recorder, `DotReplay.Recorder.dll`, is a separate assembly that runs inside the Target application (see [Recorder runtime](#recorder-runtime)).

#### Inputs

`Instrumentation` has no command-line inputs. It gets its inputs through the calls of `IInstrumentation`, `IProcessRunner` and `ITargetDescriber`, whose types are specified under [Core](#core):

- `Resolve`: the `TargetApplication`, and the Target method signatures and fields as the [Analyses](#analyses) Inputs define them.
- `Instrument`: the `TargetApplication`, the resolved `TargetMethod`s, the `RecordingSettings`, and the folder in which it creates its working folders, i.e. the Strategy's `WorkDirectory`.
- `Run`: a `ProcessLaunch`, the timeout and the cancellation.
- `Read`: the recording folder and `maxCalls`.
- `Describe`: a `TargetDescriptionRequest`: `--file` and `--line`, the `source` and `assembly` of the front end's recording configuration, if any, and the front end's workspace folder, if any.

It reads these files:

- the folder of the Target application's assembly, with its subfolders, and the assembly's portable `.pdb`, if there is one;
- `DotReplay.Recorder.dll`, in the folder of the `Instrumentation` assembly;
- the other assemblies in the folder of the Target application's assembly and in the folder of DotReplay's own .NET runtime, only to find out which value types are ref structs (see `Weaver`);
- the recording (see [Recording format](#recording-format));
- for `Describe` only: `--file`, the `.cs` files of the source folder and the project file (see `TargetDescriber` and `SourceCompiler`), the `net8.0` reference assemblies of the compile check of [Test Generation](#test-generation), the assemblies in the folder of `assembly`, if the request has it, and, to propose `assembly`, the `.dll` files in the `bin` folders of the front end's workspace folder.

#### Components

```mermaid
flowchart LR
  CLI["Cli: StageFactory"] -- "constructs" --> INS
  AN["Analysis: AnalysisStage, Strategy"] -- "IInstrumentation" --> SVC
  RN["Running: TestProjectBuilder, TestHostRunner"] -- "IProcessRunner" --> RUNR
  CLID["Cli: Controller"] -- "ITargetDescriber" --> DESC
  subgraph INS["Instrumentation"]
    SVC["InstrumentationService"]
    INSP["AssemblyInspector"]
    WEAV["Weaver"]
    DEP["ApplicationDeployer"]
    RUNR["TargetProcessRunner"]
    READ["RecordingReader"]
    DESC["TargetDescriber"]
    LOC["TargetLocator"]
    COMP["SourceCompiler"]
    SYMN["SymbolNames"]
    CAPV["CapturableValues"]
    SUGG["OptionsSuggester"]
  end
  subgraph RECDLL["DotReplay.Recorder.dll"]
    HOOK["StartupHook"]
    CR["CallRecorder"]
    VS["ValueSerializer"]
    TN["TypeNames"]
    LOG["ThreadLog"]
    PM["ProcessMarkers"]
  end
  APP["Instrumented Target application"]
  DIR[(".dotreplay/instrumented/, .dotreplay/recording/")]
  CORE["Core"]
  SVC --> INSP
  SVC --> WEAV
  SVC --> DEP
  SVC --> RUNR
  SVC --> READ
  DESC --> LOC
  DESC --> COMP
  DESC --> SYMN
  DESC --> CAPV
  DESC --> SUGG
  DEP -- "copies the application, writes the woven assembly" --> DIR
  RUNR -- "starts" --> APP
  RECDLL -. "runs inside" .-> APP
  HOOK --> PM
  HOOK --> LOG
  PM --> LOG
  CR --> VS
  CR --> TN
  PM --> TN
  VS --> TN
  CR --> LOG
  LOG -- "per-thread files" --> DIR
  READ -- "reads the recording" --> DIR
  INS --> CORE
```

`InstrumentationService` finds `DotReplay.Recorder.dll` next to its own assembly, so the `Cli` passes it no path (see `StageFactory` under [Controller](#controller)). `Instrumentation` does not reference the Recorder: `InstrumentationService` reads it with Mono.Cecil, `Weaver` refers to its methods, and the woven Target application calls them.

`TargetDescriber` uses none of the classes of the recording, neither `Weaver` and `ApplicationDeployer` nor the Recorder, so `describe-target` does not need the instrumentation used for recording, as the contract requires. It applies the rules of `AssemblyInspector` to what Roslyn reads from the source (see `TargetLocator` and `CapturableValues`).

#### Flow

The numbers are the steps of [analysis.md](use-cases/analysis.md). The caller is `AnalysisStage` in step 3 and the Strategy, e.g. `RecordStrategy`, in step 5.

```mermaid
sequenceDiagram
  participant C as Caller
  participant S as InstrumentationService
  participant I as AssemblyInspector
  participant W as Weaver
  participant D as ApplicationDeployer
  participant R as TargetProcessRunner
  participant A as Instrumented Target application
  participant RD as RecordingReader
  C->>S: 3. Resolve(application, methods, fields)
  S->>S: read the assembly with Mono.Cecil
  S->>I: Resolve(module, methods, fields)
  S-->>C: ResolvedTargets (with every missing method and field)
  C->>S: 5. Instrument(application, targets, settings, directory)
  S->>S: read the assembly with its .pdb again, and the Recorder
  S->>I: Check(module, targets)
  S->>W: Weave(module, targets, recorder)
  S->>D: Deploy(application, module, targets, settings, directory)
  D->>D: copy the application to instrumented/, write the woven assembly and targets.json
  S-->>C: InstrumentedApplication
  C->>S: Run(launch, timeout, cancellation)
  S->>R: Run
  R->>A: start dotnet with the copied assembly and the arguments
  A->>A: StartupHook, then Main, whose woven code records each call
  A-->>R: exit, or killed when the timeout fires or the User cancels
  R-->>C: TargetRun
  C->>S: Read(recording folder, maxCalls)
  S->>RD: merge the per-thread files
  S-->>C: Recording
```

`Resolve` and `Instrument` each read the assembly anew, so `InstrumentationService` keeps no state between the calls: `Instrument` finds the Target methods and fields by the metadata tokens of `TargetMethod` and `CapturedIdentifier`, after `AssemblyInspector` has checked that the tokens still name them.

Test running uses only `TargetProcessRunner`: for the build and for each test host, in step 3 of [tests_run.md](use-cases/tests_run.md).

```mermaid
sequenceDiagram
  participant B as TestProjectBuilder or TestHostRunner
  participant R as TargetProcessRunner
  participant P as dotnet build, or the test host
  B->>R: 3. Run(launch, timeout, cancellation)
  R->>P: start dotnet build … or dotnet exec …
  alt the process ends
    P-->>R: exit code
  else the timeout fires (3.a or 3.b) or the User cancels (*.a)
    R->>P: kill the process tree
  end
  R-->>B: TargetRun
```

`describe-target` uses only `TargetDescriber`, in steps 2 to 5 of [target_description.md](use-cases/target_description.md):

```mermaid
sequenceDiagram
  participant C as Controller
  participant D as TargetDescriber
  participant L as TargetLocator
  participant O as OptionsSuggester
  participant SC as SourceCompiler
  participant V as CapturableValues
  C->>D: Describe(request, cancellation)
  D->>D: parse the file with Roslyn, choose the source folder and the project file
  D->>L: 2. Locate(syntax tree, line)
  L-->>D: LocatedMethod: the declaration, or NO_TARGET_METHOD (2.a) or UNSUPPORTED_TARGET_METHOD (2.b)
  D->>SC: 3. Compile(source folder, project file, syntax tree, folder of assembly)
  D->>D: 3. the method's symbol, signature and types, or UNSUPPORTED_TARGET_METHOD (2.b), which is checked first, or UNRESOLVED_TYPE (3.a)
  D->>V: 4. Select(the method's symbol)
  D->>O: 5. Suggest(request, project file, the method's signature)
  D-->>C: TargetDescriptionResult
```

An error ends the steps, and the result is the contract's error document, which `TargetDescriber` builds from the error's code and message.

#### Interface design

`InstrumentationService`, `TargetProcessRunner` and `TargetDescriber` implement the interfaces of [Core](#core) and add no public member:

```csharp
public sealed class TargetProcessRunner : IProcessRunner { … }

public sealed class InstrumentationService(TargetProcessRunner runner) : IInstrumentation { … }
    // its Run is the runner's

public sealed class TargetDescriber : ITargetDescriber { … }
```

The woven code calls the Recorder through these public members of `DotReplay.Recorder.dll`:

```csharp
namespace DotReplay.Recorder;

public static class CallRecorder
{
    public static CallId Enter(int targetId, Type[]? typeArguments, object?[] values);
        // typeArguments: null for a method that is not generic and not of a generic type
    public static void Exit(CallId call, object?[] values);
    public static void Threw(CallId call, object?[] values, Exception exception);
}

public readonly record struct CallId(Guid LogId, long Number);  // default: a call that is not recorded

public sealed class NotCaptured(string type)                     // a value that the woven code does not record
{
    public string Type { get; } = type;                          // its declared type, as in captured
}
```

The Recorder does not reference `Core`, so its `CallId` is its own copy of the `CallId` of [Core](#core). None of its members throws into the Target application (see [Recorder runtime](#recorder-runtime)). .NET calls `StartupHook`, which it requires in the global namespace:

```csharp
public static class StartupHook
{
    public static void Initialize();                             // before Main
}
```

#### Class design

```mermaid
classDiagram
  class IProcessRunner {
    <<interface>>
  }
  class IInstrumentation {
    <<interface>>
  }
  class InstrumentationService
  class TargetProcessRunner
  class AssemblyInspector {
    +Resolve(module, methods, fields)$ ResolvedTargets
    +Check(module, targets)$
  }
  class Weaver {
    +Weave(module, targets, recorder)$
  }
  class ApplicationDeployer {
    +Deploy(application, module, targets, settings, directory)$ InstrumentedApplication
  }
  class RecordingReader {
    +Read(directory, maxCalls)$ Recording
  }
  class ITargetDescriber {
    <<interface>>
  }
  class TargetDescriber
  class TargetLocator {
    +Locate(tree, line)$ LocatedMethod
  }
  class SourceCompiler {
    +Compile(sourceFolder, projectFile, tree, assemblyFolder)$ Compilation
  }
  class SymbolNames {
    +Type(symbol)$ TypeName
    +Signature(symbol)$ MethodSignature
  }
  class CapturableValues {
    +Select(symbol)$ IReadOnlyList~CapturableValue~
  }
  class OptionsSuggester {
    +Suggest(request, projectFile, signature)$ Suggestion
  }
  IProcessRunner <|-- IInstrumentation
  IProcessRunner <|.. TargetProcessRunner
  IInstrumentation <|.. InstrumentationService
  InstrumentationService --> TargetProcessRunner
  InstrumentationService --> AssemblyInspector
  InstrumentationService --> Weaver
  InstrumentationService --> ApplicationDeployer
  InstrumentationService --> RecordingReader
  ITargetDescriber <|.. TargetDescriber
  TargetDescriber --> TargetLocator
  TargetDescriber --> SourceCompiler
  TargetDescriber --> SymbolNames
  TargetDescriber --> CapturableValues
  TargetDescriber --> OptionsSuggester
```

| Class | Responsibility |
| --- | --- |
| `InstrumentationService` | Implements `IInstrumentation` with the classes below, and its `Run` with the `TargetProcessRunner` that the `Cli` gives it. `Resolve` reads the Target application's assembly with Mono.Cecil. `Instrument` reads it again, with its portable `.pdb` if that can be read, and reads `DotReplay.Recorder.dll`. Each call disposes of the modules it read before it returns. It wraps every expected failure of the classes below in an `InstrumentationException`, as [Core](#core) specifies: an assembly that Mono.Cecil cannot read, a file or folder that cannot be read, created, copied, written or removed, a metadata token that no longer names its target, a method that cannot be woven, or a recording that cannot be read. |
| `AssemblyInspector` | Works on the module that `InstrumentationService` read. Resolves each signature as the [Analyses](#analyses) Inputs describe. It finds the declaring type by converting the text into the form Mono.Cecil uses (`Outer/Inner` for a nested type, ``Box`1`` for a generic one); in one C# assembly a namespace and a type cannot have the same full name, so the conversion is unambiguous. A parameter matches when its modifier is that of the metadata parameter, i.e. `out` for a by-reference parameter with the `[Out]` flag, `in` for one with `IsReadOnlyAttribute`, `ref` for any other by-reference parameter and none otherwise, and when its type's text equals that of the Mono.Cecil type, for a by-reference parameter the type it refers to, after the `?` of `TypeName` is resolved (see [Core](#core)), with or without the namespace of that type and of each type in its type arguments, so `List<int>` matches `System.Collections.Generic.List<System.Int32>`; outer types are never left out. A type parameter is compared by its owner, the method or a type, and its position, counting those of the outer types first, as the metadata and `typeArguments` do, not by its name: a name in a parameter type refers to the type parameter of that name that the signature declares on the method, otherwise on the innermost type that declares it. Mono.Cecil wraps a type in its custom modifiers, e.g. the `modreq(IsVolatile)` of a `volatile` field or the `modreq(InAttribute)` of an `in` parameter of a virtual method; `AssemblyInspector` looks through them, so the text of a type and whether it is by-reference are those of the type inside. Types of other assemblies are compared by their names and never resolved: when it checks whether a Target method's type derives from a field's declaring type, it stops at the first base type in another assembly. A method that the Target application has but that cannot be targeted (see [Limitations and open points](#limitations-and-open-points-4)), i.e. an accessor, an operator, a finalizer, a method without a body or a method whose parameter or return types are or contain a pointer or function pointer, e.g. `int*[]`, counts as missing, and its message says why. So does a signature that matches several methods; its message lists their full signatures. Resolves each field: it splits the text at its last `.` outside `<>` into the declaring type, found as for a signature, and the field's name, a form that `RequestBuilder` has checked (see [Controller](#controller)). It binds each field to the Target methods that can read it (see [Analyses](#analyses) Inputs), a constant or a field whose type is or contains a pointer or function pointer to none, and reports **all** missing methods and fields at once (flow 3.a). Builds each `TargetMethod` with its metadata token and its `CapturedIdentifier`s, numbered from 0: the parameters, then the bound fields in `--fields` order, named as the [Analyses](#analyses) Output says, each field with its `FieldToken`. Builds each type name as a `TypeName` of `Core` from the Mono.Cecil type, so that Mono.Cecil types never reach `Core`. For `Instrument`, `Check` throws `InstrumentationException` when a metadata token no longer names a method that matches its signature, or a field with its name and type, e.g. after the Target application was rebuilt since `Resolve`. |
| `Weaver` | Weaves the Target methods, which it finds by their metadata tokens in the module that `InstrumentationService` read again; `ApplicationDeployer` writes the result. The woven code calls the Recorder (see Interface design): `Enter(targetId, typeArguments, values)` returns a call id, which is passed to `Exit(callId, values)` and `Threw(callId, values, exception)`. `values[i]` is the value of `captureId` `i`: the arguments, then the bound fields. `typeArguments` holds those of the declaring type, its outer types first, then those of the method, in the order of `targets.json` (see [Recording format](#recording-format)). A value that is not recorded is passed as a `NotCaptured` with its declared type, and the Recorder writes it as `skipped` (`UNSUPPORTED`): a `ref`, `out` or `in` parameter, a ref struct such as `Span<T>`, or a `TypedReference`. To find out whether a value type of another assembly is a ref struct, and only for that, it resolves the type in the folder of the Target application's assembly or in that of DotReplay's own .NET runtime; a value type that it cannot resolve is not recorded either. Like `AssemblyInspector`, it looks through custom modifiers, so it boxes the type inside them, while the field references it creates keep them, since the runtime matches a field's signature with its modifiers. Per method shape: <ul><li>**Ordinary:** `Enter` at the start. The body is wrapped in two nested protected blocks. The inner one has an exception filter that stores the exception in a local and returns `false`, so it never catches the exception. The outer one has a `fault` block, which runs after the method's own `finally` blocks and calls `Threw` with the stored exception. So the exception handling of the Target application is unchanged, and the exit snapshot shows the state after the `finally` blocks. Every `ret` leaves to one exit block after the protected blocks, which calls `Exit`.</li><li>**Generic** (method or type): the open definition is woven once. Values are boxed with `box !T`/`box !!T`, and the call's type arguments are passed with `ldtoken !T`/`!!T` and `Type.GetTypeFromHandle`. Fields of a generic type are referenced through the instantiation of the Target method's own type, or of the base type it derives from.</li><li>**`async`:** the state machine type is found from the method's `AsyncStateMachine` attribute. `Enter` runs in the kick-off method, which still holds the arguments, and the call id is stored in a field added to the state machine before `Start`. In `MoveNext`, `Exit` runs before the builder's `SetResult` and `Threw` before `SetException`. They read the arguments and `this`, and through it the bound instance fields, from the state machine: from the compiler's field of an argument or of `this`, and otherwise from a field that the Weaver adds and sets in the kick-off method before `Start`. The exit is recorded when the task completes, possibly on another thread. A task that never completes leaves the call unfinished.</li><li>**Iterator:** the state machine type is found from the method's `IteratorStateMachine` attribute. `Enter` runs in the stub, and the call id is stored in a field added to the iterator. `Exit` runs when `MoveNext` returns `false` or `Dispose` is called before the end, and `Threw` when `MoveNext` throws, through the same filter and `fault` blocks; a field added to the iterator marks the end as recorded, so a later `MoveNext` or `Dispose` records nothing. Here the filter stores the exception in another added field, and `Dispose` records no `Exit` while that field is set: the compiler's own `fault` block in `MoveNext` calls `Dispose` before the woven one runs. `Exit` and `Threw` read the arguments and `this` as for `async`, an argument from its working copy, e.g. `x`, not from its initial value `<>3__x`; the fields added for them are set in the stub. `GetEnumerator` copies the call id and the fields added for `this` and the arguments when it creates a new enumerator. A call enumerated more than once ends more than once; `TraceBuilder` keeps its earliest end. An iterator that is never enumerated leaves the call unfinished. An async iterator, found from its `AsyncIteratorStateMachine` attribute, catches every exception in its `MoveNext`, so it ends as an `async` method does: `Exit` runs before its promise's `SetResult(false)` and `Threw` before its `SetException`. Its `Enter`, its call id and the fields added for `this` and the arguments are as above, and `GetAsyncEnumerator` copies them as `GetEnumerator` does.</li></ul> A method that two `TargetMethod`s name is woven once, with the first `targetId`. The woven code adds no synchronization: no lock and no write to a shared static field (only `CallRecorder` writes its call total); the call id lives in a local or in an added field. |
| `ApplicationDeployer` | Creates the working folders `instrumented/` and `recording/` in the given folder, named as `SessionDirectory.NameOf` gives them (see [Core](#core)), after it removes any left by an earlier `Instrument`. Copies the folder of the Target application's assembly, with its subfolders, to `instrumented/`. Writes the woven module over the copy of the assembly, and new symbols over the copy of the `.pdb` when `InstrumentationService` could read it, so that the `.pdb` matches the woven assembly. A strong-name signature is not renewed; .NET 8 does not check it. Writes `recording/targets.json`. Its `ProcessLaunch` runs `dotnet <the copied assembly> <the application arguments>` in the `WorkingFolder` of the `TargetApplication`, so that relative paths resolve as without DotReplay; `AppContext.BaseDirectory` still differs. Its `Environment` sets `DOTNET_STARTUP_HOOKS` to the full path of `DotReplay.Recorder.dll`, replacing any value the User set, so that `deps.json` stays unchanged also for applications with NuGet dependencies, and passes the recording folder and the `RecordingSettings` to the Recorder (see [Recorder runtime](#recorder-runtime)). |
| `TargetProcessRunner` | Implements `IProcessRunner`. Starts the `dotnet` found on the `PATH` with the arguments of a `ProcessLaunch` as an argument list (no shell), in its `WorkingFolder`, with DotReplay's environment plus its `Environment`, and with DotReplay's standard input, output and error. When the cancellation is already requested, it starts no process and returns a `TargetRun` with `Cancelled` set and no exit code. It waits up to the timeout, or without a limit for `Timeout.InfiniteTimeSpan`. It kills the whole process tree when the timeout fires, when the cancellation is requested, or when waiting fails with an unexpected exception, which it then rethrows. `Run` returns only after the process it started has ended. A process that cannot start is an `InstrumentationException` with the text of the start error. |
| `RecordingReader` | Reads the recording into one `Recording`, in two passes, without holding a whole file in memory. The first pass merges the `enter` events of all files by timestamp, log id and number, the order of `TraceBuilder` (see [Analyses](#analyses)), comparing log ids as `Guid`s: each file already holds its `enter` events in that order. It keeps the first `maxCalls` calls and collects the markers. The second pass collects, from every file, the `thread` events of the threads that entered a kept call, and the `exit` and `threw` events of the kept calls. It names the type arguments of each call from `targets.json`. A last line without its line break, cut off by a kill or a failed write, is dropped; any other line that cannot be read, and a `targets.json` that cannot be read, is an `InstrumentationException`. `Started` and `ProcessExited` say whether there is a `start` and a `processExit` event, `Unhandled` is the earliest `unhandled` event, and `CallLimitReached` is set when a file has a `callLimit` event or calls beyond the first `maxCalls` were cut. |
| `TargetDescriber` | Implements `ITargetDescriber` as the Flow shows, and returns a `TargetDescriptionResult`: a Target description, or the contract's error document, which it builds from the code and message of the error, `NO_TARGET_METHOD`, `UNSUPPORTED_TARGET_METHOD` or `UNRESOLVED_TYPE`, with a message that says what to do. The source folder is `source` of the request, else the folder of the nearest `.csproj` above `--file`, else the folder of `--file`; the project file is the nearest `.csproj` above `--file`, if any, whatever `source` says. <ul><li>`signature` is what `SymbolNames` writes. It depends only on the declaration and the types it names, so it stays the same while they do not change, as the contract requires.</li><li>`displayName` is the declaring type's short name with its outer types, then the method with its short parameter types, e.g. `Account.Withdraw(int)`.</li><li>`location` is the full path of `--file` and the line of the declaration's first modifier or, without one, of its return type, i.e. after its attributes and comments, as `location` in `tests.json` (see [Test Generation](#test-generation) Output).</li><li>`capturable` is what `CapturableValues` selects, so its `captureKey`s are unique, and `typeNames` maps their full type names to short names as in `run.json` (see [Analyses](#analyses) Output).</li><li>`suggestedOptions` and `suggestedOptionsNotes` are what `OptionsSuggester` proposes; they are left out when it proposes nothing.</li></ul> A method whose parameter or return types are or contain a pointer or function pointer cannot be targeted (see [Limitations and open points](#limitations-and-open-points-4)): `UNSUPPORTED_TARGET_METHOD`. A type of the signature, or of a value in `capturable`, that Roslyn cannot bind is `UNRESOLVED_TYPE`. `--file` that cannot be read is an `InstrumentationException`. It checks the cancellation between the steps (`OperationCanceledException`). It writes no file. |
| `TargetLocator` | Pure. Finds the method at a line in the syntax tree of `--file`: the innermost declaration whose span, its attributes included, holds the line. Lambdas, anonymous methods and local functions are skipped, so a line in one of them selects the declaration around it. It returns a `LocatedMethod`: the method's declaration, or an error code and its message. <ul><li>A method declaration with a body that is not an explicit interface implementation, in a type that is not `file`-local, is the method.</li><li>A constructor, a static constructor, a finalizer, an operator, a conversion operator, a property, indexer or event, or one of their accessors, a method without a body, an explicit interface implementation, a method of a `file`-local type or of a type nested in one, and top-level statements cannot be targeted (see [Limitations and open points](#limitations-and-open-points-4)): `UNSUPPORTED_TARGET_METHOD`, whose message names the kind. So is a line in a lambda or anonymous method whose nearest enclosing member is a field or property initializer.</li><li>Any other line, e.g. on a field or between two members, is `NO_TARGET_METHOD`.</li></ul> |
| `SourceCompiler` | Builds a Roslyn compilation in memory, as C# 12 with the preprocessor symbols of a `net8.0` Debug build, from: <ul><li>every `.cs` file in the source folder and its subfolders, except those in `bin`, `obj` and `.dotreplay` folders, and `--file`, if it lies outside;</li><li>the global usings that the .NET SDK adds for `Microsoft.NET.Sdk` when the project file enables `ImplicitUsings`, and its `Using` items;</li><li>as references, the `net8.0` reference assemblies of the compile check of [Test Generation](#test-generation) and, when the request has `assembly`, the assemblies in its folder. The front end's workspace folder is not searched, because the contract uses it only to propose `suggestedOptions`.</li></ul> A type in both the source and an assembly is taken from the source, as the C# compiler does. A file that it cannot read is left out. Compile errors are not reported: a type that cannot be bound stays an error type. |
| `SymbolNames` | Pure. Writes a Roslyn type as a `TypeName` of `Core`, in the type-name format of the [Analyses](#analyses) Output, as `AssemblyInspector` does for a Mono.Cecil type. Writes a method as the signature that `--method` takes: the declaring type with its outer types and type parameters, the method with its type parameters, and each parameter with its `ref`, `out` or `in` modifier and its type, with C# aliases for the built-in types and full names for the others, without spaces, e.g. `Com.Example.Box<T>.Put(T,System.Collections.Generic.List<int>)`. A `?` is written only on a value type. A `ref readonly` parameter gets the modifier that `AssemblyInspector` matches for its metadata (`in` with `IsReadOnlyAttribute`, otherwise `ref`); a tuple type is written as `System.ValueTuple<…>`, and `dynamic` as `object`, as in the metadata. Tests shared with `AssemblyInspector` check that the signature of every method of a sample application resolves to that method. |
| `CapturableValues` | Pure. Selects the values that can be captured for a method, with the `captureKey`s that the `record` command accepts (see [Controller](#controller) Inputs): <ul><li>each parameter as an `argument`, with `arg:<position>`, its name and its type; a `ref`, `out` or `in` parameter has the type it refers to;</li><li>then, of the fields of the method's type and of its base types, each one that `AssemblyInspector` would bind to the method (see [Analyses](#analyses) Inputs), as a `field`, with `field:<full name>`, i.e. the full name of its declaring type and its name in the metadata, its type and its `static` flag. The fields of the method's type come first, then those of its base types, nearest first, each in the order of the source, up to the first base type that is in another project or assembly, because Target methods and fields must be in the main assembly.</li></ul> A field whose type is or contains a pointer or function pointer is left out, because `record` does not bind it. An auto-property counts as its backing field, `<Name>k__BackingField`, and is shown with the property's name. Two fields with the same name are shown as `Type.field`, as in `run.json`. |
| `OptionsSuggester` | Proposes the keys of the `dotnet` part that the request lacks, `source` and `assembly`, as paths relative to the front end's workspace folder with `/` between folders, and only when there is one. It returns a `Suggestion`: the proposed keys and the notes. <ul><li>`source`: the folder of the project file, if there is one;</li><li>`assembly`: of the `.dll` files in the `bin` folders under the workspace folder that have a `.runtimeconfig.json` next to them, i.e. applications, the most recently written one whose metadata, read with Mono.Cecil, defines the method: its declaring type with a method of its signature, matched with the rules of `AssemblyInspector`. If there is none, e.g. because every build is older than the method, a note says to build the Target application, so that `assembly` is proposed with the next Target method, or to set it.</li></ul> A proposal that fails, e.g. on a folder that cannot be read, is left out. |

#### Recorder runtime

`DotReplay.Recorder.dll` runs inside the Target application, so it depends only on the .NET base class library, never on `Core` or a NuGet package whose version could clash with the Target application's. It never throws into the Target application: `StartupHook`, the methods of `CallRecorder` and the handlers of `ProcessMarkers` each catch every exception of their own.

| Class | Responsibility |
| --- | --- |
| `StartupHook` | Loaded by `DOTNET_STARTUP_HOOKS` before `Main`. Reads its configuration from the environment variables `DOTREPLAY_RECORDING_DIR`, the recording folder, and `DOTREPLAY_MAX_DEPTH`, `DOTREPLAY_MAX_ELEMENTS`, `DOTREPLAY_MAX_STRING_LENGTH`, `DOTREPLAY_MAX_VALUES` and `DOTREPLAY_MAX_CALLS`, the `RecordingSettings`; none of them holds a secret. It then removes these variables and `DOTNET_STARTUP_HOOKS` from the process environment, so that child processes of the Target application are not recorded. It installs the process markers and, last, writes the `start` event. If a step fails, there is no `start` event, and `CallRecorder` records nothing. Because it is already loaded, the woven references to the Recorder resolve without `deps.json`. |
| `CallRecorder` | The methods the woven code calls (see Interface design). Each serializes its snapshot at once, so later changes to an object do not change it. A value that fails is written as `skipped`, and an event that cannot be written is lost. `Enter` reads a call total shared by all threads. Below `maxCalls`, it writes the total plus one at once and then records the call; otherwise it writes one `callLimit` event and records no further calls on that thread. The total is read and written plainly, with no lock, `Interlocked`, `volatile` or memory barrier, so updates can be lost when threads race and more than `maxCalls` calls can be recorded; `RecordingReader` keeps exactly the first `maxCalls`. For a call it does not record, `Enter` returns the default `CallId`, which `Exit` and `Threw` ignore. `Threw` records the exception's type and its `Message`. |
| `ThreadLog` | One append-only file per thread, `<log id>.jsonl` (see [Recording format](#recording-format)), opened at the thread's first event through a `[ThreadStatic]` writer. The log id is a `Guid` created when the log is opened, because managed thread ids are reused after a thread ends. A call id is the log id and the call's number on its thread. Each event is serialized in memory, written in one write and flushed at once. After a write fails, the thread writes no further events, so only the last line of a file can be cut off. Every `enter`, `exit`, `threw` and `unhandled` event has a timestamp from `Stopwatch.GetTimestamp()`, which reads the clock without any shared variable. No lock and no `Interlocked` is used, and the call total of `CallRecorder` is the only shared mutable variable, so the Recorder adds no ordering of its own between threads (see the sharpdetect Strategy under [Swappable strategies](#swappable-strategies), and "BCL code inside the Recorder" under [Limitations and open points](#limitations-and-open-points-4)). A file stays open until the process ends or the writer of an ended thread is finalized; every event is already flushed. |
| `ValueSerializer` | Turns .NET values into contract values by reflection, building on the Mono.Cecil experiment. It reads fields only and never runs code of the Target application, such as a property getter, `ToString` or a user-defined enumerator. <ul><li>A value of a C# built-in numeric type, i.e. an integral type, `nint` and `nuint` included, `float`, `double` or `decimal`, a `bool` or a `char` is a `primitive`, and a string is a `string`. As the contract requires, an integer outside ±(2^53 − 1) and a non-finite float (`NaN`, `±Infinity`) are written as strings, and a `char` as a one-character string. An enum is a `primitive` with the enum's type and its underlying integer, e.g. `{ "kind": "primitive", "type": "Com.Example.Color", "value": 2 }`. Other numeric types, e.g. `Int128` or `Half`, are recorded as objects.</li><li>A one-dimensional array is read directly. Only the concrete collection types of `System.Collections`, `System.Collections.Generic` and `System.Collections.Concurrent` are enumerated, not types derived from them; if the enumeration throws, e.g. because another thread changed the collection, the value is written as `skipped`. Both are written as `array`. A multi-dimensional array is written as `skipped`, because `array` has no form for its dimensions. Any other `IEnumerable`, e.g. a user type or the result of a LINQ query or an iterator, is recorded as an `object` by its fields.</li><li>An `object` lists only its instance fields, those of its base types first, each by its name in the metadata, e.g. `<Name>k__BackingField` for an auto-property. A field hidden by a field of the same name in a derived type is written as `<declaring type>.<name>`, with the declaring type in the type-name format of the [Analyses](#analyses) Output, e.g. `Com.Example.Base.count`.</li><li>Each object or array of a reference type gets an `id`, numbered from 0 in its snapshot. When it occurs again, it is written as a `cycle` inside itself and as a `ref` elsewhere. A value written as `skipped` after a failure gives up the ids given inside it.</li><li>It applies `ValueLimits`: an object or array at a depth of `maxDepth` or more, counted from 0 for the captured value, a string longer than `maxStringLength`, and every value after the first `maxValues` of a snapshot are written as `truncated` (`TRUNCATED`). An array or collection with more than `maxElements` elements keeps the first `maxElements` and gets the contract's `length`.</li><li>A value it cannot serialize, e.g. a delegate, a reflection type, or the value of a field whose type is or contains a pointer or function pointer, is written as `skipped` (`UNSUPPORTED`).</li></ul> Its reflection caches are per thread. |
| `TypeNames` | Writes a reflection `Type` in the type-name format of the [Analyses](#analyses) Output, as `AssemblyInspector` writes a Mono.Cecil type through `TypeName`: the type arguments go to the type they belong to, by the arity in each metadata name (`` `n ``), and the array brackets follow C#, the outermost first, where reflection writes them the other way round. Pointers and function pointers are written as that Output says. A test shared with `AssemblyInspector` checks that both write the same text for the same type. |
| `ProcessMarkers` | Writes a `processExit` event on `AppDomain.ProcessExit`, and an `unhandled` event with the exception's type and `Message` on `AppDomain.UnhandledException`. |

The Recorder shares no mutable state between threads except the call total: its configuration and recording folder are set by `StartupHook` before `Main` and only read afterwards.

#### Recording format

The recording is written while the Target application runs, so a crash or a kill keeps everything up to the last flushed event. Its folder holds:

- `targets.json`, written by `ApplicationDeployer`: an array with one entry per `targetId`, `{ "type": […], "method": […] }`, with the names of the generic parameters of the Target method's declaring type, those of its outer types first, and of the method, in the order of the metadata. `RecordingReader` names the type arguments of a call by them, because the Recorder sees only the runtime types.
- `<log id>.jsonl`, written by `ThreadLog`: one file per thread that wrote an event, in UTF-8, with one event per line, each line ended by a line break. A log id is written in the `Guid` format `D`, e.g. `0f8fad5b-d9cb-469f-a165-70867728950e`, in the file name as in the key `log`.

Each event is a JSON object written on one line, without indentation; otherwise it follows the JSON conventions of [Core](#core), except that a `thread` event without a name has no `name`. Its key `event` names its kind, and its other keys are:

| `event` | Written | Other keys |
| --- | --- | --- |
| `start` | by `StartupHook`, before `Main` | |
| `thread` | by `Enter`, before the first `enter` of its thread | `managedId`: the managed thread id; `name`: the thread's name, left out when it has none |
| `enter` | by `Enter` | `target`: the `targetId`; `number`: the call's number on its thread, from 0; `timestamp`; `typeArguments`: the type names of the call's type arguments, only for a method that is generic or of a generic type; `entry`: a snapshot |
| `exit` | by `Exit` | `log` and `number`: the call id; `timestamp`; `exit`: a snapshot |
| `threw` | by `Threw` | `log` and `number`; `timestamp`; `exception`: its type; `message`: its `Message`, left out when it is `null`; `exit`: a snapshot |
| `callLimit` | by `Enter`, at the first call of its thread beyond `maxCalls` | |
| `processExit` | by `ProcessMarkers`, on `AppDomain.ProcessExit` | |
| `unhandled` | by `ProcessMarkers`, on `AppDomain.UnhandledException` | `timestamp`; `exception`; `message`, as for `threw` |

A `timestamp` is a value of `Stopwatch.GetTimestamp()`, and `log` is the log id of the thread that entered the call, i.e. the name of its file. A snapshot is an object with one value per `captureId`, read with `ContractJson.Recording`. Only a top-level `null` has no `type`; `TraceBuilder` adds the declared type (see [Analyses](#analyses)).

#### Output

`Instrumentation` writes only into the two working folders that `Instrument` creates in the Strategy's `WorkDirectory`, i.e. in `.dotreplay/`. The analysis stage removes them at its end (R33, see [Modules](#modules)):

- `.dotreplay/instrumented/`: the copy of the Target application's folder, with the woven assembly and its `.pdb`. It may hold secrets (see "Copy of the Target application" under [Analyses](#limitations-and-open-points)).
- `.dotreplay/recording/`: the recording (see [Recording format](#recording-format)).

The rest of its output is what its methods return, which the analysis stage turns into `run.json` and `trace.json` (see [Analyses](#analyses) Output): the `CapturedIdentifier`s of `Resolve` and the `Recording` of `Read`. `Describe` writes nothing; the `Cli` prints its `TargetDescriptionResult` (see [Controller](#controller)). Their type names are in the type-name format of that Output. The application arguments are passed to the process as an argument list and never written (R18).

#### Failures

This section describes the failures that `Instrumentation` raises. Which error code each stage reports, and what it then writes, is in the stage's Failures table. The numbers are the steps of [analysis.md](use-cases/analysis.md), and for `Describe` those of [target_description.md](use-cases/target_description.md).

| Failure | Raised by | Reported by the caller as |
| --- | --- | --- |
| Mono.Cecil cannot read the Target application's assembly | `Resolve`: `InstrumentationException` | `MISSING_TARGET_APPLICATION` (2.a) |
| A Target method or field is missing, a method cannot be targeted or its signature matches several methods, or a field cannot be read by any Target method | `AssemblyInspector`: the `Missing` of `ResolvedTargets` | `MISSING_TARGET_METHODS` (3.a) |
| The assembly or the Recorder cannot be read again, a metadata token no longer names its target, the assembly cannot be woven, or a working folder cannot be removed, created or written | `Instrument`: `InstrumentationException` | `INSTRUMENTATION_FAILED` (5.d) |
| A process cannot start | `TargetProcessRunner`: `InstrumentationException` | `INSTRUMENTATION_FAILED` (5.d); in test running, `TEST_BUILD_FAILED` for the build and `INTERNAL_ERROR` for a test host (see [Test Running](#test-running)) |
| The recording cannot be read | `Read`: `InstrumentationException` | `INSTRUMENTATION_FAILED` (5.d) |
| The timeout fires, or the User cancels | `TargetProcessRunner`: `TimedOut` or `Cancelled` of the `TargetRun`, after it killed the process tree, if it started one | `TIMEOUT` (5.b) or `CANCELLED` (\*.a); in test running, see [Test Running](#test-running) |
| The Recorder did not load, the Target application crashed, or `maxCalls` was reached | `RecordingReader`: `Started`, `ProcessExited`, `Unhandled` and `CallLimitReached` of the `Recording` | as `RecordStrategy` decides (see [Analyses](#analyses)): `INSTRUMENTATION_FAILED` (5.d), `TARGET_CRASHED` (5.c), or `PARTIAL` without an error code (5.f) |
| A value cannot be captured, or exceeds a limit | `ValueSerializer`, `CallRecorder`: `skipped`, `truncated`, or an array with `length` | the value markers `UNSUPPORTED` for `skipped` and `TRUNCATED` for `truncated` (5.a); an array with `length` has no marker (R29) |
| The Recorder fails inside the Target application | `StartupHook`, `CallRecorder` and `ProcessMarkers`, which catch the exception | no error: the value is `skipped`, or the event is lost; without a `start` event, `INSTRUMENTATION_FAILED` (5.d), as above |
| `--file` cannot be read | `Describe`: `InstrumentationException` | `INVALID_ARGUMENTS` (1.a) |
| The line is not inside a method, or the method there cannot be targeted | `TargetLocator`, or `TargetDescriber` for a type that is or contains a pointer or function pointer: the contract's error document in the `TargetDescriptionResult` | `NO_TARGET_METHOD` (2.a) or `UNSUPPORTED_TARGET_METHOD` (2.b) |
| A type of the signature, or of a value that can be captured, cannot be resolved | `TargetDescriber`: the contract's error document in the `TargetDescriptionResult` | `UNRESOLVED_TYPE` (3.a) |
| No built application defines the method, or a proposal fails | `OptionsSuggester` | no error: a note in `suggestedOptionsNotes` (5.a), or no proposal |

#### Limitations and open points

- **Single assembly:** Target methods and fields must be in the main assembly given by `--assembly`, so methods in the other assemblies of the Target application cannot be targeted yet.
- **Values not recorded:** the values of `ref`, `out` and `in` parameters, of ref structs such as `Span<T>`, of pointers, function pointers and the types that contain them, and of `TypedReference`, and multi-dimensional arrays, are written as `skipped` (`UNSUPPORTED`).
- **Methods that cannot be targeted:** constructors and static constructors; property, indexer and event accessors; operators; finalizers; methods without a body, e.g. abstract ones; local functions; lambdas and anonymous methods; explicit interface implementations; methods of `file`-local types; top-level statements; methods whose parameter or return types are or contain a pointer or function pointer, e.g. `int*[]`, because such a value can be neither recorded nor rebuilt and a call needs unsafe code. The tuple shorthand `(int,string)` cannot be written in a signature.
- **Same method twice:** a Target method given twice, e.g. as `Add(int,int)` and `Add(Int32,Int32)` or `Add(System.Int32,System.Int32)`, is woven once; its calls are recorded for the first `targetId`, and the other has none.
- **Uncaught exceptions:** an exception that nothing catches ends the process before the `fault` block runs, so its call is recorded as unfinished. The `unhandled` event still names the exception (`TARGET_CRASHED`).
- **Exception messages:** the Recorder reads `Exception.Message`, which runs code of the Target application when an exception type overrides it.
- **Field names:** a value's fields are named as in the metadata, so an auto-property shows as `<Name>k__BackingField`. A hidden field is written as `<declaring type>.<name>`, which test generation sets on that base type (see `ValueRebuilder` under [Test Generation](#test-generation)).
- **Child processes:** processes started by the Target application are not recorded, because `StartupHook` removes its environment variables.
- **Generic, `async` and iterator methods** are designed above and are implemented in the M3 activity "Analysis of .NET-specific constructs; list of unsupported ones". That activity also verifies async iterators (`IAsyncEnumerable<T>`), designed as above, including their early end through `DisposeAsync`, and `ValueTask` and custom async method builders, which are woven through their builder's `SetResult` and `SetException` like `Task`.
- **Startup hook:** loading the Recorder through `DOTNET_STARTUP_HOOKS` is to be verified in M2. The fallback is to add the Recorder to the copied `deps.json`.
- **Startup hooks of the User:** a `DOTNET_STARTUP_HOOKS` that the User has set is replaced, so the User's own startup hooks do not run in the recording.
- **Startup hooks turned off:** a Target application whose `runtimeconfig.json` turns startup hooks off (`System.StartupHookProvider.IsSupported`) does not load the Recorder, so the analysis ends with `INSTRUMENTATION_FAILED`.
- **Shared frameworks:** `Weaver` resolves the value types of other assemblies only in the Target application's folder and in DotReplay's own .NET runtime, so a parameter or bound field whose declared type is a value type of ASP.NET Core or Windows Desktop is not recorded. Target applications on these frameworks are to be verified in the M3 activity "Analysis of .NET-specific constructs; list of unsupported ones".
- **BCL code inside the Recorder:** reflection, `Guid.NewGuid`, file writes and the enumeration of some concurrent collections, e.g. `ConcurrentBag<T>`, whose locks the Target application's threads also take, may synchronize internally. This is to be verified in O1 with the probe of the SharpDetect experiment: two threads that do not overlap and write a field without a lock. The race must still be reported on the instrumented Target application, and the sharpdetect Strategy must drop a report of the race on the call total of `CallRecorder` itself.
- **Probe effect:** recording slows every call, so the interleaving of threads can differ from a run without instrumentation. It can only be kept small (R14). Reading a bound static field at the entry of a call can also run its type's static constructor earlier than without instrumentation.
- **Start order:** calls that start on different threads at nearly the same time are ordered only as precisely as the timestamp. Such calls are concurrent, so either order is valid.
- **Several runs:** `Instrument` creates one recording folder, so a Strategy that starts its `Launch` more than once gets every run in one recording; it calls `Instrument` again for a fresh one.
- **Processes after the Strategy:** `Instrumentation` keeps no list of the processes it started. A Strategy that returns while a `Run` it started on another thread still waits leaves that process running until its timeout fires; if DotReplay has ended by then, the process keeps running.
- **Process tree:** killing a process tree, at a timeout as at a cancellation, misses the descendants whose parent has already ended.
- **Start-up time (R15):** the Target application is woven again on every run. Caching the instrumented copy is left to O2.
- **Forms of the Target application (R19):** only a framework-dependent `.dll` for .NET 8 on x64, run with `dotnet`, is addressed, and nothing checks the form. Self-contained, single-file, ReadyToRun and x86 applications, and other target frameworks, are not; a `net8.0` test project cannot reference an assembly of a newer framework.
- **`dotnet` on the `PATH`:** the Target application, the build and the test host run with the `dotnet` found on the `PATH`; no other .NET installation can be chosen.
- **`describe-target` from the source:** `SourceCompiler` runs neither MSBuild nor source generators, and reads of the project file only `ImplicitUsings` and its `Using` items, so code that other preprocessor symbols select is not seen. A type that neither the source folder nor the .NET 8 reference assemblies define, e.g. one of a NuGet package, of another project or of a source generator, is found only in the folder of `assembly`. So until the configuration gives `assembly`, such a type is `UNRESOLVED_TYPE`, and the contract's error document carries no proposal of `assembly`; its message says to build the Target application and set `assembly`. Types of the ASP.NET Core and Windows Desktop shared frameworks are in neither place, so they are never resolved (see "Shared frameworks" above), which every message of `UNRESOLVED_TYPE` says too. A source folder that holds several projects, or a Session directory whose `tests/` lies in it, is compiled as one, so a type defined twice can be `UNRESOLVED_TYPE` too.
- **Same rules twice:** `TargetLocator` and `CapturableValues` apply to Roslyn symbols the rules that `AssemblyInspector` applies to Mono.Cecil types, and `SymbolNames` writes the signatures that `AssemblyInspector` parses; tests shared by both check that they agree. A Target description of source that differs from the built Target application can still name a method or field that the `record` command reports as missing (`MISSING_TARGET_METHODS`).
- **Speed of `describe-target`:** it parses every `.cs` file of the source folder and searches the `bin` folders of the front end's workspace folder, so in a large project or workspace it may take longer than the few seconds that the contract expects. This is to be measured in M2.

### Core

> **NOTE:** This section specifies how the `Core` module is built. It covers the parts of R9, R18, R22, R24, R26–R29 and R33 that `Core` provides: the models of the Session directory, which are `Core`'s form of the contract's schemas, with their readers and writers; the stage interface with its error codes; the interfaces through which the stages, and the `Cli` for `describe-target`, use `Instrumentation`; and the models of the output of `describe-target`. `Core` implements the formats that the contract (`e85ddcd`, see [Overview](#overview)) and the Output of each stage specify, and adds no behaviour of a stage. The Strategy API also lives in `Core`, but is specified in [Analyses](#analyses).

`Core` depends only on the .NET base class library, `System.Text.Json` included. Every type of this section is public.

#### Session directory

`Core` has no command-line inputs. It reads and writes the files of the Session directory below; `SessionDirectory` names each one, except `tests/`, by a member of `SessionFile` or `SessionFolder`. Besides the temporary file `<file>.tmp` of a file above (see Output), any other file in the Session directory is left alone, except by `Empty` (see [Modules](#modules)).

| Path | Member | Content specified in | Written by | Read by |
| --- | --- | --- | --- | --- |
| `run.json` | `SessionFile.Run` | [Analyses](#analyses) Output; `counts.tests`, `status` and `error` also [Test Generation](#test-generation) Output | analysis; edited by test generation | test generation, Cli |
| `trace.json` | `SessionFile.Trace` | [Analyses](#analyses) Output | analysis | test generation |
| `tests.json` | `SessionFile.Tests` | [Test Generation](#test-generation) Output | test generation | test running |
| `results.json` | `SessionFile.Results` | [Test Running](#test-running) Output; when empty, [Test Generation](#test-generation) Output | test generation (empty), test running | test running, Cli |
| `request.json` | `SessionFile.Request` | the Record request as read (see [Controller](#controller)) | analysis, for the `record` command | no stage |
| `manifest.json` | `SessionFile.Manifest` | [Controller](#controller) Output | Cli | Cli |
| `tests/` | | [Generated test project](#generated-test-project) | test generation | the User |
| `.dotreplay/` | `SessionFolder.Private` | the rows below | | |
| `.dotreplay/target.json` | `SessionFile.Target` | [Analyses](#analyses) Output. Keys: `assembly`, `source` (left out without `--source`) and `workingFolder`, each a full path; no `schemaVersion` | analysis | test generation |
| `.dotreplay/test-running.json` | `SessionFile.TestRunning` | [Test Running](#test-running) Output; no `schemaVersion` | test running | test running |
| `.dotreplay/tests/` | `SessionFolder.TestProject` | [Generated test project](#generated-test-project) | test generation | test running (the build) |
| `.dotreplay/build/` | `SessionFolder.Build` | [Test Running](#test-running) Output | `dotnet build` of test running | the test host of test running |
| `.dotreplay/instrumented/` | `SessionFolder.Instrumented` | [Instrumentation](#instrumentation) | `Instrumentation` | the instrumented Target application |
| `.dotreplay/recording/` | `SessionFolder.Recording` | [Instrumentation](#instrumentation) | the Recorder; `targets.json` by `Instrumentation` | `Instrumentation` |
| `.dotreplay/generation/` | `SessionFolder.Generation` | [Test Generation](#test-generation) | test generation | test generation |
| `.dotreplay/running/` | `SessionFolder.Running` | [Test Running](#test-running) Output | test running | test running |

#### Components

```mermaid
flowchart LR
  USERS["Cli, stages, Instrumentation, custom Strategy"]
  subgraph CORE["Core"]
    SD["SessionDirectory, TraceReader, TestsWriter"]
    JSON["ContractJson"]
    MOD["Models of the files"]
    STI["Stage interface: StageReport, StageError, ErrorCode"]
    API["IProcessRunner, IInstrumentation, ITargetDescriber"]
    SIG["MethodSignature, TypeName"]
    STRAT["Strategy API (see Analyses)"]
  end
  DIR[("Session directory")]
  USERS --> CORE
  SD --> JSON
  JSON --> MOD
  SD -- "reads, writes, removes" --> DIR
```

The stages and the Cli read and write the files of the table only through `SessionDirectory`. The folders are filled by their owners, e.g. `.dotreplay/build/` by `dotnet build`; `SessionDirectory` gives their paths and removes them.

#### Interface design

```csharp
public sealed class SessionDirectory(string path)            // the full path of the Session directory
{
    public bool Exists { get; }
    public bool MayBeEmptied { get; }                         // empty, only manifest.json, or holds run.json or request.json (record)
    public void Create();                                     // the folder itself, for the analysis
    public string PathOf(SessionFolder folder);
    public static string NameOf(SessionFolder folder);       // its own name, e.g. "instrumented"

    // null: the file does not exist
    public RunFile? ReadRun();
    public TraceReader? OpenTrace();
    public TestsFile? ReadTests();
    public ResultsFile? ReadResults();
    public ManifestFile? ReadManifest();
    public TargetApplication? ReadTarget();                   // without arguments
    public int? ReadTestTimeout();                            // in seconds

    // atomic (see Output)
    public void WriteRun(RunFile run);
    public void WriteTrace(TraceFile trace);
    public TestsWriter CreateTests();
    public void WriteResults(ResultsFile results);
    public void WriteRequest(byte[] content);                 // the Record request as read
    public void WriteManifest(ManifestFile manifest);
    public void WriteTarget(TargetApplication application);   // never its arguments (R18)
    public void WriteTestTimeout(int seconds);

    public void PublishTestProject(string folder);            // to tests/ and .dotreplay/tests/; not atomic

    // R33
    public void Remove(SessionFile file);
    public void RemoveTestProject();                          // in tests/ and .dotreplay/tests/
    public void RemoveFolder(SessionFolder folder);
    public bool TryRemoveFolder(SessionFolder folder);        // false instead of an error, for a warning
    public void Empty();                                      // every file and folder but manifest.json, for record
}

public enum SessionFile { Run, Trace, Tests, Results, Request, Manifest, Target, TestRunning }
public enum SessionFolder { Private, TestProject, Build, Instrumented, Recording, Generation, Running }

public sealed class TraceReader : IDisposable
{
    public int SchemaVersion { get; }
    public IReadOnlyList<TraceThread>? Threads { get; }
    public IReadOnlyList<TraceFinding>? Findings { get; }
    public IEnumerable<TraceCall> Calls();                    // one call at a time, in file order
}

public sealed class TestsWriter : IDisposable
{
    public int Count { get; }
    public void Add(TestEntry test);
    public void Complete();
}

public static class ContractJson
{
    public static JsonSerializerOptions Files { get; }       // the files of the Session directory, and the output of describe-target
    public static JsonSerializerOptions Recording { get; }   // the recording of Instrumentation
}
```

**Stage interface.** The stages share no interface type: each has `Validate` and `Run`, and test generation and test running also `Fail` (see [Modules](#modules) and [Controller](#controller)). The stage interface that `Core` holds is the types they exchange with the controller:

```csharp
public sealed class StageError(ErrorCode code, string message) : Exception(message)
{
    public ErrorCode Code { get; }
    public string Text { get; }                               // "<CODE>: <message>"
}

public sealed record StageReport(StageStatus Status, ErrorCode? Code, string? Message);
public enum StageStatus { Complete, Partial, Failed }
public enum StageName { Analysis, TestGeneration, TestRunning }
public enum ErrorCode { … }                                   // one member per error and fault code of errors.md
```

`IProcessRunner` and `IInstrumentation` are implemented in [Instrumentation](#instrumentation):

```csharp
public interface IProcessRunner
{
    TargetRun Run(ProcessLaunch launch, TimeSpan timeout, CancellationToken cancellation);
        // starts no process when the cancellation is already requested;
        // kills the process tree when the timeout fires or the cancellation is requested;
        // Timeout.InfiniteTimeSpan: no timeout;
        // throws InstrumentationException when the process cannot start
}

public interface IInstrumentation : IProcessRunner
{
    ResolvedTargets Resolve(TargetApplication application,
                            IReadOnlyList<MethodSignature> methods, IReadOnlyList<string> fields);
    InstrumentedApplication Instrument(TargetApplication application,
                                       IReadOnlyList<TargetMethod> targets,
                                       RecordingSettings settings, string directory);
        // directory: the WorkDirectory of the Strategy, in which it creates its working folders;
        // its Launch already carries the DOTREPLAY_* environment of the Recorder
    Recording Read(string recordingDirectory, int maxCalls);
}
```

`Instrument`, `Run` and `Read` throw `InstrumentationException` when the instrumentation fails, and `Resolve` when Mono.Cecil cannot read the assembly. Its message carries the text of the exception that caused it, never an application argument (R18). Each stage maps it to its own error code (see the Failures of [Analyses](#analyses), and `TestProjectBuilder` and `TestHostRunner` of [Test Running](#test-running)).

`ITargetDescriber` is implemented in [Instrumentation](#instrumentation) too, and only the `Cli` uses it, for `describe-target`:

```csharp
public interface ITargetDescriber
{
    TargetDescriptionResult Describe(TargetDescriptionRequest request, CancellationToken cancellation);
        // throws InstrumentationException when --file cannot be read,
        // and OperationCanceledException when the cancellation is requested
}
```

Signatures and type names:

```csharp
public sealed class MethodSignature
{
    public static MethodSignature Parse(string text);        // FormatException when it is not a signature
    public string Text { get; }                              // as the User wrote it
    public TypeName DeclaringType { get; }                   // with its type parameters, e.g. Ns.Box<T>
    public string Name { get; }
    public IReadOnlyList<string> TypeParameters { get; }     // of the method, e.g. T of Max<T>
    public IReadOnlyList<SignatureParameter> Parameters { get; }
}

public sealed record SignatureParameter(ParameterModifier Modifier, TypeName Type);
public enum ParameterModifier { None, Ref, Out, In }

public sealed class TypeName : IEquatable<TypeName>          // equal when their text is equal
{
    public TypeName(IReadOnlyList<TypeNamePart> parts, IReadOnlyList<int> arrayRanks, bool nullable, int pointers = 0);
    public static TypeName Parse(string text);               // FormatException when it is not a type name
    public IReadOnlyList<TypeNamePart> Parts { get; }        // the names between the dots
    public IReadOnlyList<int> ArrayRanks { get; }            // in the order of the brackets; empty: no array
    public bool Nullable { get; }                            // a ? that only the metadata can resolve
    public int Pointers { get; }                             // the number of * after the name, before any array brackets
    public string ShortName { get; }
    public override string ToString();                       // the type-name format; an unresolved ? stays
}

public sealed record TypeNamePart(string Name, IReadOnlyList<TypeName> TypeArguments);
```

#### Types

All types below are immutable records, except the exceptions, which are classes, and the enums. The records of `run.json` and `results.json`, i.e. `RunFile`, `RunTarget`, `CapturedIdentifier`, `RecordedFields`, `RunCounts`, `ResultsFile`, `ResultsError` and `TestResult`, also have `OtherKeys`: an init-only `IReadOnlyDictionary<string, JsonElement>`, empty by default, with the keys the record does not know, as read.

**Contract files.** The models of contract v1 (`e85ddcd`). What their keys hold is specified in the Output of the stage that writes the file (see [Session directory](#session-directory)).

- `RunFile(SchemaVersion, Language, Targets, TypeNames?, TraceMode?, Recorded?, Counts?, Status, Error?, CreatedAt)`: `run.json`. `Targets` is a list of `RunTarget(TargetId, Signature, Captured)`, with `Signature` a `MethodSignature` and `Captured` a list of `CapturedIdentifier`; `TypeNames` a map from full to short names; `Recorded` a `RecordedFields`; `Counts` a `RunCounts(Calls?, Tests?)`; `Status` a `RunStatus { Ok, Failed }`; and `Error` the text `"<CODE>: <message>"`.
- `CapturedIdentifier(CaptureId, Kind, Name, Type, FieldToken?)`: an entry of `captured`, with `Kind` a `CaptureKind { Argument, Field }`. `FieldToken` is the metadata token of a captured field, which `AssemblyInspector` keeps; it is not part of the file.
- `TraceFile(SchemaVersion, Threads?, Calls, Findings?)`: `trace.json`, with `TraceThread(ThreadId, NativeId, Name?)` and `TraceCall(CallIndex, Target, Thread?, TypeArguments?, Entry, Exit?, Outcome?)`. `Exit` is a `CallExit`: `Finished(Snapshot)`, or `Unfinished` for a call that did not finish; `null` leaves the key out, when `recorded.exit` is false. `TraceFinding(Kind, Detector, Calls, Threads)` is a Finding in `trace.json` (O1): a `Finding` whose calls are `callIndex`es and whose threads are `threadId`s. O1 adds its other keys, as for `Finding`.
- `Snapshot(Values)`: the captured values of one point of a call, `ContractValue`s by `captureId`.
- `CallOutcome`: `Returned`, or `Threw(Exception, Message?)` with the exception's type name.
- `TypeArguments(Type, Method)`: the `typeArguments` of a call, as two lists of `TypeArgument(Name, Type)`.
- `TestsFile(SchemaVersion, Tests)`: `tests.json`, with `TestEntry(TestId, Name?, Group?, Location?, CallIndices?)` and `TestLocation(File, Line?)`; `File` is relative to the Session directory, with `/` between folders. Test generation writes every key; `ReadTests` reads only `TestId`, because test running, its only reader, uses nothing else (see `TestSuiteReader`).
- `ResultsFile(SchemaVersion, Error?, Results)`: `results.json`, with `Error` a `ResultsError(Message)` and `TestResult(TestId, Status, DurationMs?, Message?, StackTrace?)`, where `Status` is a `TestStatus { Passed, Failed, Error, Timeout, Skipped }` and `DurationMs` a `double`.
- `ContractValue`: the contract's value model (`value.schema.json`), one record per `kind`: `PrimitiveValue(Type, Literal)`, `StringValue(Type, Value)`, `NullValue(Type?)`, `ObjectValue(Type, Id?, Fields)`, `ArrayValue(Type, Id?, Elements, Length?)`, `TextValue(Type, Id?, Text)`, `RefValue(Type, Id)`, `CycleValue(Type, Id)`, `TruncatedValue(Type)` and `SkippedValue(Type)`. `Literal` is a `JsonElement`: the number, boolean or string as written, so that no number is rounded. `Fields` is a list of names and values in the order of the fields. A `NullValue` has no `Type` only in a `RecordedCall`, for a top-level `null`; `TraceBuilder` adds it (see [Analyses](#analyses)). A type name is the text of the type-name format; `TypeName` parses it where its parts are needed.

**`manifest.json`**, DotReplay's own file:

- `ManifestFile(SchemaVersion, Stages, NextStep?)`, with `Stages` a `ManifestEntry(StageReport Report, DateTimeOffset CompletedAt)` by `StageName`.

**Backend-private files.** `.dotreplay/target.json` is read and written as a `TargetApplication` without arguments, and `.dotreplay/test-running.json` as its number of seconds.

**Instrumentation.** The other types of `IProcessRunner` and `IInstrumentation`:

- `TargetApplication(AssemblyPath, Arguments, SourceFolder?, WorkingFolder)`: the full path of `--assembly`, the application arguments, kept in memory only (R18), the full path of `--source`, and the folder the Target application runs in: the current directory of the analysis command, or `baseDir` under the `record` command. Read from `.dotreplay/target.json`, it has no arguments.
- `TargetMethod(TargetId, Signature, MetadataToken, Captured)`: a resolved Target method, with its `MethodSignature`, the metadata token that `AssemblyInspector` keeps, and its `CapturedIdentifier`s. `ResolvedTargets(Targets, Missing)` holds the resolved ones in `--method` order, and a message for each missing method or field ([analysis.md](use-cases/analysis.md) 3.a).
- `RecordingSettings(Limits, MaxCalls)`, with `Limits` a `ValueLimits(MaxDepth, MaxElements, MaxStringLength, MaxValues)`: the limits of the Recorder (R29) and `maxCalls`.
- `InstrumentedApplication(Launch, RecordingDirectory)`: how to start the woven copy, and the folder the Recorder writes to. `ProcessLaunch(Arguments, WorkingFolder, Environment)`: the arguments after `dotnet`, the folder the process runs in, and the environment variables set on top of DotReplay's own. `TargetRun(ExitCode?, TimedOut, Cancelled)`: the exit code, none when the cancellation was requested before the process started, and whether the timeout fired or the cancellation was requested by the time the process ended.
- `Recording(Calls, Threads, Started, ProcessExited, Unhandled?, CallLimitReached)`: what `RecordingReader` read: the calls and their threads, whether there is a `start` and a `processExit` event, the exception type and message of an `unhandled` event as a `CallOutcome.Threw`, and whether there is a `callLimit` event or calls beyond the first `maxCalls` were cut.
- `RecordedCall(Id, TargetId, StartTimestamp, TypeArguments?, Entry, Ends)`: one `enter` event, with its `CallId(LogId, Number)`, i.e. the log id of the thread that entered the call, a `Guid`, and its per-thread number, a `long`, and the entry `Snapshot`. `TypeArguments` is a `TypeArguments`. `Ends` holds every `exit` and `threw` event with that call id, each as `RecordedEnd(Outcome, Timestamp, Exit)`: a `CallOutcome` and the exit `Snapshot`. It is empty for a call that did not finish. `RecordedThread(LogId, ManagedThreadId, Name?)` is a `thread` event.

**`describe-target`.** The types of `ITargetDescriber`, with the models of the output of `describe-target` (`describe-target.schema.json`), which the `Cli` writes with `ContractJson.Files`:

- `TargetDescriptionRequest(File, Line, Source?, Assembly?, WorkspaceFolder?)`: the full paths of `--file`, of `source` and `assembly` of the configuration's `dotnet` part, and of the front end's workspace folder, and `--line`. `Source` and `Assembly` are null when the configuration lacks them or none was given.
- `TargetDescriptionResult`: `Described(TargetDescription)`, a Target description, or `Refused(TargetDescriptionError)`, the contract's error document.
- `TargetDescription(SchemaVersion, Signature, DisplayName, Location, Capturable, TypeNames?, SuggestedOptions?, SuggestedOptionsNotes?)`, with `Signature` a `MethodSignature`, `Location` a `SourceLocation(File, Line)`, `Capturable` a list of `CapturableValue(CaptureKey, Kind, Name, Type, Static?)` with `Kind` a `CaptureKind`, `TypeNames` a map from full to short names, and `SuggestedOptions` a map from the `dotnet` keys `source` and `assembly` to the proposed paths.
- `TargetDescriptionError(SchemaVersion, Error)`: the contract's error document, with `Error` a `DescriptionError(Kind, Message)`, `Kind` a `DescriptionErrorKind { NoTarget, Unsupported, Unresolved }`, and `Message` the text `"<CODE>: <message>"`.

**Exceptions.**

- `SessionFileException(File, Reason)`: a file of the Session directory that cannot be read or does not match its model (see Class design), with `File` a `SessionFile`. Its message is `<file>: <reason>`, e.g. `trace.json: calls[3].entry.0 has no type`.
- `InstrumentationException(Message, Cause?)`: thrown as described under Interface design.

**Strategy API.** `IAnalysisStrategy`, `AnalysisContext`, `StrategyResult`, `RunEnd`, `RecordedFields`, `StrategyOptions`, `StrategyException` and `Finding` live in `Core` and are specified in [Analyses](#analyses).

#### Class design

```mermaid
classDiagram
  class SessionDirectory
  class TraceReader {
    +Calls() TraceCall
  }
  class TestsWriter {
    +Add(test)
    +Complete()
  }
  class ContractJson
  class MethodSignature {
    +Parse(text)$ MethodSignature
  }
  class TypeName {
    +Parse(text)$ TypeName
  }
  class IProcessRunner {
    <<interface>>
    +Run(launch, timeout, cancellation) TargetRun
  }
  class IInstrumentation {
    <<interface>>
    +Resolve(application, methods, fields) ResolvedTargets
    +Instrument(application, targets, settings, directory) InstrumentedApplication
    +Read(directory, maxCalls) Recording
  }
  class ITargetDescriber {
    <<interface>>
    +Describe(request, cancellation) TargetDescriptionResult
  }
  SessionDirectory --> TraceReader
  SessionDirectory --> TestsWriter
  SessionDirectory --> ContractJson
  TraceReader --> ContractJson
  TestsWriter --> ContractJson
  MethodSignature --> TypeName
  IProcessRunner <|-- IInstrumentation
```

| Class | Responsibility |
| --- | --- |
| `SessionDirectory` | Reads, writes and removes the files of the table under [Session directory](#session-directory), and gives the paths of its folders. <ul><li>A read throws `SessionFileException` when the file cannot be read or does not match its model: it is not JSON; a key that the model requires (a member without `?`) is missing, except a key of `recorded`, which reads as `true`, the contract's default; a key of the model has another JSON type; or a value cannot be converted to its member, e.g. a value outside its enum, a `signature` that `MethodSignature` cannot parse, a time that is not a date-time, or a snapshot key that is not a `captureId`. A `null` reads as a missing key, except for `exit` (see Output). Keys the model does not know are ignored, or kept in `OtherKeys`. The contract's other rules, e.g. `schemaVersion` 1, are checked by the stage. A stored timeout that is not a positive integer is a `SessionFileException` too.</li><li>A write creates `.dotreplay/` when it needs it. A create, write, copy, move or removal that fails with an I/O error or a denied access throws `StageError(SESSION_DIRECTORY_ERROR)` with the path and the system's message. Removing a file or folder that does not exist is not an error.</li><li>`Remove` also removes the file's temporary file (see Output). `RemoveTestProject` removes in `tests/` only the files of the [Generated test project](#generated-test-project), and `tests/` itself if it is then empty, and all of `.dotreplay/tests/`. `Empty` removes every file and folder in the Session directory except `manifest.json`, which belongs to the controller, also those DotReplay does not own; it is used only by the `record` command. It removes `run.json` and `request.json` last, so that a directory it could not empty still passes `MayBeEmptied`.</li><li>`PublishTestProject` copies the files of a folder into `tests/`, keeping the other files there, and then moves the folder to `.dotreplay/tests/`.</li></ul> |
| `TraceReader` | Reads `trace.json` without holding its calls in memory (R22): opening it reads every key but `calls`, and `Calls()` reads the calls one at a time. So the order of the keys does not matter. A call that does not match its model throws `SessionFileException` when it is reached. |
| `TestsWriter` | Writes `tests.json`, with `schemaVersion` 1 first, one test at a time into its temporary file (R22). `Complete` ends the JSON and renames the file to `tests.json`; `Dispose` without `Complete` removes the temporary file and does not throw. |
| `ContractJson` | The `System.Text.Json` options and converters of every model, which implement the JSON conventions under Output. `Files` requires `type` on every value. `Recording`, for the recording of [Instrumentation](#instrumentation), also reads a `null` value without `type`. |
| `MethodSignature` | Parses the signature format of the [Analyses](#analyses) Inputs, e.g. `Ns.Type.Method(int,string)` or `Ns.Box<T>.Put(T)`, as `MethodSpec` and `TypeNames` did in the Mono.Cecil experiment, and keeps the text as the User wrote it. Whitespace is ignored, except between a modifier and its type. The method's name, with its type parameters, follows the last `.` outside `<>` before `(`; the text before that `.` is `DeclaringType`. `AssemblyInspector` and `TargetResolver` resolve its parts against the metadata. |
| `TypeName` | Parses and writes the type-name format of the [Analyses](#analyses) Output. `ShortName` gives the short name of `typeNames`, as that Output defines it. A part that starts with `<`, as the names of compiler-generated types do (`<>c__DisplayClass0_0`, `<Run>d__1`), runs to its matching `>` and on to the next `.`, `<`, `,`, `>`, `[` or `*`. Parsing also accepts what a signature may hold: <ul><li>A C# keyword for a built-in type becomes its full name, e.g. `int` becomes `System.Int32`.</li><li>`?` after a value-type keyword gives `System.Nullable<…>`, e.g. for `int?`. After `string`, `object` or `]` it is dropped, because the type is a reference type. After any other name it sets `Nullable`, which the resolvers turn into `System.Nullable<…>` for a value type or a `struct`-constrained type parameter, and drop otherwise; `ToString` writes it as a `?` after the name, before any array brackets.</li></ul> The text does not say which parts are namespaces and which are types, nor whether a part such as `T` is a generic parameter; the resolvers find the namespaces and types in the metadata, and the generic parameters among those that the signature declares (see `AssemblyInspector` of [Instrumentation](#instrumentation)). `ArrayRanks` follow the C# brackets, so `System.Int32[][,]` is an array of `System.Int32[,]`. `Pointers` counts the `*` after the name and its `?`, so `System.Int32*[]` is an array of pointers. A function pointer is one part, `delegate*`, whose type arguments are its parameter types and then its return type. |

#### Output

**JSON conventions** of every file that `ContractJson` writes:

- UTF-8 without BOM, indented by two spaces.
- A record is written as an object whose keys are the camel-case names of its members, in the order of its parameters under Types, followed by its `OtherKeys`. A value and an outcome start with `kind`.
- Other forms: a `Snapshot`, and the `Fields` of an `ObjectValue`, are objects of their values. `CallExit.Finished` is its snapshot, and `CallExit.Unfinished` is `null`, as the contract requires. A `MethodSignature` is its `Text`. A `Literal` is the key `value`, written as read, so that a number keeps every digit. A `ManifestEntry` is the flat object of the [Controller](#controller) Output, and the keys of `target.json` are given under [Session directory](#session-directory). `FieldToken` is not written. A `TargetDescriptionResult` is written as the document it holds, a `TargetDescription` or a `TargetDescriptionError`.
- A member that is `null` is left out, and so is an empty `findings` (see [Analyses](#analyses) Output). The one exception is the `name` of a thread without a name, written as `null`, as in the golden files.
- Other empty lists and maps are written, e.g. `calls: []`, `captured: []` and `callIndices: []`.
- The keys of a `Snapshot` are its `captureId`s as decimal strings, in ascending order. `typeNames` is in the ordinal order of the full names, and `stages` in the order of `StageName`.
- Enum members are written in camel case, e.g. `ok`, `argument`, `passed` and `testGeneration`, except `StageStatus`, in upper case (`COMPLETE`), and `ErrorCode`, as its code (`INVALID_ARGUMENTS`).
- Times are UTC, to the second, e.g. `2026-01-01T00:00:00Z` (`createdAt`, `completedAt`).

**Atomic writes** (R28). A file is written to `<file>.tmp` in its own folder, flushed to disk, and renamed over `<file>`. So a reader sees the old file or the new one, never a part of it. After a crash, the next write of the file replaces its temporary file, and `Remove` removes it (R33).

**Removal** (R33). What each stage removes, and when, is specified under [Modules](#modules); `SessionDirectory` removes only DotReplay's files, except with `Empty`.

**Versioning.** The version of the `Core` assembly is `<major>.<minor>.0.0`. The major version changes with any change that can break a custom Strategy built against an earlier version: a removed or changed public member, or a new member without a default implementation in an interface that a Strategy implements. The minor version changes with any other addition. `StrategyLoader` checks the major version (see [Analyses](#analyses)).

#### Failures

This section describes the failures that `Core` raises. Which error code or warning each caller reports, and what it then writes, is in the caller's section.

| Failure | Raised by | Reported by the caller as |
| --- | --- | --- |
| An I/O error or a denied access while the Session directory, or a file or folder in it, is created, written, copied, moved or removed | `SessionDirectory`, `TestsWriter`: `StageError(SESSION_DIRECTORY_ERROR)` | `SESSION_DIRECTORY_ERROR` in a stage, a warning in `ManifestRecorder` (see [Controller](#controller)). `TryRemoveFolder` returns `false` instead, for the warning of [Modules](#modules) |
| A file does not exist (`null`), or cannot be read or does not match its model (`SessionFileException`) | `SessionDirectory`, `TraceReader` | as [Test Generation](#test-generation), [Test Running](#test-running) and the [Controller](#controller) say for that file |
| A signature or type name cannot be parsed (`FormatException`) | `MethodSignature`, `TypeName` | `INVALID_ARGUMENTS` in `RequestBuilder`. A signature in `run.json` that cannot be parsed is a `SessionFileException` of `ReadRun`. A type name in `trace.json` that cannot be parsed is no error: test generation skips the tests that need it (see `ValueRebuilder` under [Test Generation](#test-generation)) |
| A model that cannot be written, e.g. a value without `Type` | `ContractJson` | a defect of the System: `INTERNAL_ERROR`, like any unexpected exception |

#### Limitations and open points

- **No schema check:** a read checks only the model, and the stage checks only the rules it lists. A file that breaks another rule of the schema, e.g. a negative `durationMs`, is accepted. The black-box tests check the schemas.
- **Rename on Windows:** a rename fails while another process holds the file open without delete sharing, e.g. an editor, and the stage ends with `SESSION_DIRECTORY_ERROR`; for `manifest.json`, the Cli prints a warning.
- **Several files:** each file is written atomically, but an output of several files is not published as a whole (R28, see [.limits.md](.limits.md#decisions-and-limitations)).