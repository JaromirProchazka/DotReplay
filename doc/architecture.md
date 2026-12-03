# Architecture

## Overview

DotReplay is a modular monolith: one CLI program built from modules with explicit, tested boundaries. It consists of a Back-end API, a controller, stages, a model and shared modules:

- **Back-end API (public interface).** The `dotreplay` CLI with its commands, options, exit codes and error codes, and the versioned file formats of the Session directory (R9, R26, R28). Users and other programs use DotReplay only through it. Nothing inside DotReplay depends on any particular client. The file formats follow version 1 of the shared [Auto Debugger contract](https://github.com/norilanda/debug-infra-gentests/tree/develop/vs-code-extension/contract), as of upstream commit `e2d15b2`: `run.json`, `trace.json`, `tests.json` and `results.json`. That version records several Target methods per run (`targets[]`), an optional thread table (`threads[]`) and a `timeout` test result. DotReplay adds what the contract allows: its own `manifest.json`, the backend-private `.dotreplay/` folder, a `typeArguments` key on the calls of generic Target methods in `trace.json`, and, for the concurrency Strategies (O1), a `findings` key in `trace.json`.
  - `dotreplay [options]`: the full run ([pipeline_run.md](use-cases/pipeline_run.md), R6).
  - `dotreplay analyze [options]`: the analysis stage.
  - `dotreplay generate-tests --run-dir <dir>`: the test generation stage.
  - `dotreplay run-tests --run-dir <dir> [--test <testId>]…`: the test running stage, as the contract defines it.
- **Controller.** Part of the `Cli` host module. Each stage command names one stage, and the controller calls that stage and nothing else. Around that call it parses the configuration, keeps secrets in memory, maps failures to error codes and writes the Manifest. It never decides which stage runs next. That decision belongs to whoever calls the CLI (R23). The one exception is the full run, which the contract expects: it calls the three stages in a fixed order and stops after the first `FAILED` or cancelled (`CANCELLED`) stage. It never chooses a step based on a stage's output. At the end it writes a next-step hint for the User to the Manifest and to the standard output (R6).
- **Stages.** Analysis, test generation and test running, one for each use case. Each stage is a separate module. Stages do not know about each other. Each reads its input from the model and writes its output to the model (R10, R11, R23).
- **Model.** The Session directory, which is the file part of the Back-end API.
- **Shared modules.** They are not stages, so using them does not break R23.
  - `Core`: the data formats of the Session directory (schemas, value model, readers and writers) and the stage interface with its error codes. It is used by all modules.
  - `Instrumentation`: the Mono.Cecil weaver, the recorder runtime and a process runner with timeouts. It is used only by the Analysis and Running stages. The Running stage uses only its process runner, because the contract's `run-tests` must not need the instrumentation used for recording.

The analysis stage runs exactly one Strategy per run (R24, R25). A command-line flag or the Run configuration selects it:

- `record` is the default and the only Strategy in the main goals.
- `interleaving`, `fuzzing` and `sharpdetect` are optional Strategies (O1).
- A custom Strategy can be loaded from a user assembly.

Every Strategy writes the analysis output file in the same format (the contract's `trace.json`), as R24 requires, so test generation works with the output of any Strategy. Strategies are never combined in one run, so their interactions never need to be handled.

## Context

```mermaid
flowchart LR
  DEV["User: C#/.NET developer"] -- "CLI commands" --> SYS
  CLIENT["Any Back-end API client, e.g. a GUI (outside this project)"] -. "CLI commands, reads session files" .-> SYS
  subgraph SYS["DotReplay"]
    CLI["dotreplay CLI"]
    MODEL[("Session directory")]
  end
  CLI -- "instruments and runs" --> APP["Target application (.NET 8, x64, Windows)"]
  CLI -- "generates and runs" --> TESTS["Generated xUnit tests"]
```

DotReplay is used mainly from the command line, or through an independent front end. Both communicate with the System the same way: they give commands through the CLI and read the results from the JSON files in the Session directory, which follow the documented Back-end API. On command, the System runs the Target application with instrumentation, generates a Test suite, and runs it.

## Structure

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
  CLI --> GEN
  CLI --> RUN
  AN -. "loads one Strategy" .-> CUSTOM
  GEN -. "selects one" .-> GENS
  AN --> INS
  RUN --> INS
  Stages --> CORE
  INS --> CORE
  CORE --> MODEL
```

The System is a modular monolith with a dispatching controller. The controller, in the `Cli` module, calls the stage modules (analysis, test generation, test running), which are mutually decoupled: no stage module references another. The stages write their outputs as JSON files in the Session directory (the model) through the `Core` writers. Any Back-end API client can use these outputs. The analysis stage runs one swappable Strategy, selected by the Run configuration or a command-line flag. The Analysis module creates the built-in Strategy or loads the custom one. Solid arrows are compile-time dependencies, and the dotted arrow is the run-time loading of a custom Strategy.

The **test generation stage has swappable test generators**. They are built into the Generation module behind one interface. The run configuration or a command-line flag selects one generator per run, as it selects the strategy in analysis. The default generator is exhaustive combinatorial testing (R31, R32). The temporal trace-based and LLM-based generators of the Java Auto-debugger can be added in O2. A concurrency generator produces tests from the findings of the concurrency strategies (R8, R30, O1). It runs in addition to the selected generator whenever the analysis output contains findings. The contract lists each call in the `callIndices` of at most one test, so the test of a Finding lists the calls of that Finding, and the tests of the selected generator leave those calls out; a test left with no calls has `callIndices: []`. Unlike strategies, generators are not loaded from user assemblies: every strategy writes the common format (R24), so the built-in generators can read the output of any strategy, including a custom one.


## Custom strategies

The default **record strategy** simply records the traces of the target methods, as the Java Auto-debugger does. It runs the instrumented target application once, without influencing it. For every call of a target method, it records the argument values and the selected fields at the entry and at the exit, together with the outcome of the call.

A **sharpdetect strategy** uses SharpDetect for testing concurrent applications in O1, as a custom strategy. SharpDetect itself captures only primitive values and object IDs, not complex values, so it is used only for concurrent applications. In the M1 experiment, SharpDetect found a deadlock and a data race. Its findings, joined with the values recorded by the Mono.Cecil recorder, were enough to generate one test per bug. Each test fails on the buggy code and passes on the fixed code. This holds under the following conditions:
  -  SharpDetect reports only where a bug is, so the argument values must come from the Mono.Cecil recorder.
  -  The recorder must not synchronize threads. Its locks add an ordering between the threads that can hide data races from SharpDetect. The Recorder of the analysis stage therefore takes no shared lock (see [Recorder runtime](#recorder-runtime)).
  -  SharpDetect reports only deadlocks that actually happen in the analysed run.
  -  Its HTML report is its only output, so the SharpDetect version is pinned.
  -  The generated tests reproduce a bug reliably only if DotReplay controls the thread schedule in the test. Without that, a bug is reproduced only sometimes.


## Stages

The controller calls each stage in two steps:

1. **Validate.** The stage checks its input: the Run configuration for analysis, and the outputs of the earlier step, read from the model through `Core`, for generation and running. If the input is invalid or missing, the stage writes the failure where the contract requires it (the analysis and test generation stages set the status of `run.json` to `failed`, and the test running stage writes the top-level `error` of `results.json`) and reports a documented error code (see [errors.md](errors.md)). Nothing else is run.
2. **Run.** The stage does its job and writes its result back to the model through `Core`. The controller then writes the Manifest, which marks the output as `COMPLETE`, `PARTIAL` or `FAILED`.

Each stage cleans up after itself (R33):

- **Before its first write**, also before it writes a failure, the stage removes the files of an earlier run that its output replaces:
  - The analysis stage removes every file DotReplay owns in the Session directory: `run.json`, `trace.json`, `tests.json`, `results.json`, the generated test sources, `manifest.json` and `.dotreplay/`.
  - The test generation stage removes `tests.json`, `results.json`, the generated test sources, `counts.tests` in `run.json`, and the Manifest entries of test generation and test running.
  - The test running stage replaces only the results of the tests it runs and keeps the other results, as the contract's `run-tests` requires.
- **Only files DotReplay owns are removed.** Any other file in the Session directory is left alone. A file that cannot be removed ends the stage with `SESSION_DIRECTORY_ERROR`.
- **At its end**, also after a failure, the stage removes its working folders. A working folder that cannot be removed, e.g. because a killed process still holds a file, is reported as a warning on the standard error output and is removed at the start of the next run.

Configuration errors are found before any stage starts, so they write and remove nothing. The one exception is `INVALID_ARGUMENTS` of `run-tests` when `--run-dir` names an existing directory: as the contract requires, it is written as the top-level `error` of `results.json` (see [errors.md](errors.md)).

### Controller 

<!-- TODO: Write specification for the Controller. -->

### Analyses

The interaction with this stage is described in the `doc/use-cases/analysis.md` use-case. 

> **NOTE:** This section specifies how the stage is built. It covers R1–R3, R7, R13, R16–R18, R21, R24–R29 and R33. The design follows the two M1 experiments in [`demo/feasibility_experiment_mono_cecil/`](../demo/feasibility_experiment_mono_cecil) and [`demo/feasibility_experiment_sharpdetect/`](../demo/feasibility_experiment_sharpdetect), and fixes the gaps they left open: a call that throws, a crash or a timeout that loses the recording, a Recorder lock that hides data races, the `deps.json` of the Target application, and generic, `async` and iterator Target methods.

#### Inputs

Every option can be given on the command line or as a key of the Run configuration file. Options on the command line override the file. The keys are new for the real System. The mock follows the Java Auto-debugger CLI, which allows only one method.

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--assembly` | `assembly` | The Target application: its main `.dll`. Required. | |
| `--method` (repeatable) | `methods` | Target methods, e.g. `Com.Example.Calculator.Add(int,int)`, written as described below. At least one is required. | |
| `--fields` | `fields` | Target variables as full names, e.g. `Com.Example.Account.balance`, separated by commas outside `<>`. | none |
| `--args` | `args` | The application arguments. They are passed to the process as an argument list and never written to a file (R18). | none |
| `--source` | `source` | The source folder of the Target application. The analysis stage only passes it on, for the source references in tests (R12). | none |
| `--output-dir` | `outputDir` | The Session directory. Required. | |
| `--strategy` | `strategy` | A built-in Strategy name, or in the file an object `{ "assembly": …, "type": …, "options": {…} }` (R25). | `record` |
| `--strategy-assembly` | `strategy.assembly` | The `.dll` of a custom Strategy. `--strategy` then names its type, if the assembly holds more than one. | |
| `--strategy-option key=value` (repeatable) | `strategy.options` | Options handed to the Strategy's `Validate`. | none |
| `--timeout` | `timeoutSeconds` | The longest time the Target application may run (R27). | 300 s |
| `--max-depth` | `maxDepth` | The deepest nesting of a captured value (R29). | 32 |
| `--max-elements` | `maxElements` | The most elements recorded of one array or collection (R29). | 100 |
| `--max-string-length` | `maxStringLength` | The most characters recorded of one string (R29). | 1000 |
| `--max-values` | `maxValues` | The most values recorded in one snapshot, nested values included (R29). | 10000 |
| `--max-calls` | `maxCalls` | The most calls recorded in one run (flow 5.f). | 100000 |

The Java CLI options `--parameters`, `--static-method` and `--void-method` are dropped: Mono.Cecil reads the parameters, and whether a method is static or void, from the metadata. A limit that is not a positive integer is reported with `INVALID_ARGUMENTS`.

**Target method signatures** are written as in the C# source: `Namespace.Type.Method(parameter types)`.

- Parameter types are C# aliases (`int`) or full names (`System.Int32`). They may be arrays (`int[]`), nullable (`int?`) or generic types (`List<int>`), and may have a `ref`, `out` or `in` modifier.
- Nested types are written with dots, as in the source, e.g. `Com.Example.Outer.Inner.Run()`.
- Generic types and methods are written with their type parameters, e.g. `Com.Example.Box<T>.Put(T)` or `Com.Example.Util.Max<T>(T,T)`. Type parameters are matched by count. The open definition is selected, so every instantiation is recorded.
- `AssemblyInspector` converts the text into the form Mono.Cecil uses (`Outer/Inner` for a nested type, ``Box`1`` for a generic one). In one C# assembly a namespace and a type cannot have the same full name, so the conversion is unambiguous.
- `run.json` keeps each signature as the User wrote it.
- The methods that cannot be written this way are listed in [Limitations and open points](#limitations-and-open-points).

**Fields are bound to the Target methods that can read them.** The woven code reads a field directly in IL, so a field is bound only where the runtime allows that access:

- A static field is bound to every Target method that can access it; a `private` field of another type, for example, is not bound. A static field of a generic type is bound only to the Target methods of that type, where its instantiation is known.
- An instance field is read from `this`. It is bound to the instance Target methods whose type is the field's declaring type or derives from it, if they can access it; a `private` field of a base type is not bound to the methods of a derived type. Static Target methods have no `this`, so no instance field is bound to them.

A field that no Target method can read is reported with `MISSING_TARGET_METHODS`, and the message says why. Fields are part of the Target methods term ("methods and variables").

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
  subgraph INS["Instrumentation"]
    INSP["AssemblyInspector"]
    WEAV["Weaver"]
    DEP["ApplicationDeployer"]
    RUNR["TargetProcessRunner"]
    READ["RecordingReader"]
    RECDLL["DotReplay.Recorder.dll"]
  end
  CUSTOM["Custom Strategy (user assembly)"]
  CORE["Core: contract model, SessionDirectory, Strategy API"]
  APP["Instrumented Target application"]
  STAGE --> LOADER
  LOADER --> REC
  LOADER -. "loads" .-> CUSTOM
  STAGE -- "IInstrumentation.Resolve" --> INSP
  REC -- "IInstrumentation" --> WEAV
  REC --> DEP
  REC --> RUNR
  REC --> READ
  STAGE --> TB
  STAGE --> RSB
  RUNR -- "starts" --> APP
  RECDLL -. "runs inside" .-> APP
  APP -- "per-thread recording files" --> READ
  AN --> CORE
  INS --> CORE
  CUSTOM --> CORE
```

`RecordStrategy` uses the `Instrumentation` services only through the `IInstrumentation` interface of `Core`, as any custom Strategy does. A custom Strategy references `Core` only.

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
  ST->>SD: remove the files of an earlier run (R33)
  ST->>S: 5. Run(context)
  S->>INS: Instrument, Run with timeout, Read recording
  S-->>ST: StrategyResult (calls, threads, findings, end)
  ST->>ST: 6. TraceBuilder, RunSummaryBuilder
  ST->>SD: write trace.json, then run.json (atomic)
  ST-->>CLI: StageReport
  CLI->>SD: write Manifest
```

When the Target application hangs or crashes (flows 5.b and 5.c), the run ends early, but the stage still writes what it has. When the User cancels (flow \*.a), the Cli cancels the `CancellationToken`, and the same path runs with `End = Cancelled` and `CANCELLED`:

```mermaid
sequenceDiagram
  participant S as RecordStrategy
  participant R as TargetProcessRunner
  participant RD as RecordingReader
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

When validation fails (flows 2.a, 3.a and 4.a), `AnalysisStage.Validate` removes the files of an earlier run, writes `run.json` with status `failed` through `RunSummaryBuilder`, and then throws a `StageError`. `AnalysisStage.Run` also writes `run.json` with status `failed` and throws a `StageError` for the errors that keep no output (flows 5.d and 5.e). Both methods turn any unexpected exception into `INTERNAL_ERROR` in the same way (flow \*.c). The Cli turns a `StageError` into the standard error output, the Manifest and the exit code; it never writes `run.json`.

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
    TargetApplication Application,             // assembly path, arguments (memory only), source
    IReadOnlyList<TargetMethod> Targets,       // TargetId = position in --method order
    TimeSpan Timeout,
    RecordingSettings Settings,                // value limits and maxCalls
    string WorkDirectory,                      // <Session directory>/.dotreplay
    IInstrumentation Instrumentation);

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

`IInstrumentation` is defined in `Core` and implemented in `Instrumentation`:

```csharp
public interface IInstrumentation
{
    ResolvedTargets Resolve(TargetApplication application,
                            IReadOnlyList<MethodSignature> methods, IReadOnlyList<string> fields);
    InstrumentedApplication Instrument(TargetApplication application,
                                       IReadOnlyList<TargetMethod> targets,
                                       RecordingSettings settings, string directory);
        // its Launch already carries the DOTREPLAY_* environment of the Recorder
    TargetRun Run(ProcessLaunch launch, TimeSpan timeout, CancellationToken cancellation);
        // kills the process tree when the timeout fires or the cancellation is requested
    Recording Read(string recordingDirectory, int maxCalls);
}
```

`Instrument`, `Run` and `Read` throw `InstrumentationException` when the instrumentation fails (`INSTRUMENTATION_FAILED`).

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

`AnalysisPlan` can only be created by `Validate`, so `Run` never sees an input that was not validated. Other `Core` types: `StageError(ErrorCode, message)`, `StageReport(StageStatus, ErrorCode?, message?)`, `ValueLimits(MaxDepth, MaxElements, MaxStringLength, MaxValues)`, `RecordingSettings(ValueLimits Limits, int MaxCalls)`, `RecordedFields(Exit, Outcome)`, `InstrumentationException`, and `MethodSignature`. `MethodSignature` is a value object that parses the signature format of [Inputs](#inputs), e.g. `Ns.Type.Method(int,string)` or `Ns.Box<T>.Put(T)`, keeps the text as the User wrote it, and resolves C# aliases, as `MethodSpec` and `TypeNames` did in the Mono.Cecil experiment.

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
  class IInstrumentation {
    <<interface>>
    +Resolve(application, methods, fields) ResolvedTargets
    +Instrument(application, targets, settings, directory) InstrumentedApplication
    +Run(launch, timeout, cancellation) TargetRun
    +Read(directory, maxCalls) Recording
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
  class InstrumentationService
  class AssemblyInspector
  class Weaver
  class ApplicationDeployer
  class TargetProcessRunner
  class RecordingReader
  IAnalysisStrategy <|.. RecordStrategy
  IInstrumentation <|.. InstrumentationService
  AnalysisStage --> StrategyLoader
  AnalysisStage --> IInstrumentation
  AnalysisStage --> TraceBuilder
  AnalysisStage --> RunSummaryBuilder
  StrategyLoader --> IAnalysisStrategy
  RecordStrategy --> IInstrumentation
  InstrumentationService --> AssemblyInspector
  InstrumentationService --> Weaver
  InstrumentationService --> ApplicationDeployer
  InstrumentationService --> TargetProcessRunner
  InstrumentationService --> RecordingReader
```

| Class | Module | Responsibility |
| --- | --- | --- |
| `AnalysisStage` | Analysis | Validates the request in the order of the use case, removes the files of an earlier run (R33), runs the Strategy, maps `RunEnd` and `CallLimitReached` to the stage status, and writes `trace.json` and `run.json`, also the failed `run.json` of an error. |
| `StrategyLoader` | Analysis | Returns a validated Strategy. Built-in catalog: `record`. `sharpdetect`, `interleaving` and `fuzzing` are named for O1; until they exist, selecting them gives `INVALID_STRATEGY` ("not available"). A custom Strategy is loaded in its own `AssemblyLoadContext` with an `AssemblyDependencyResolver`, which shares `Core` with the host, so that `IAnalysisStrategy` is the same type on both sides. `INVALID_STRATEGY` when the file is missing, the load fails, the assembly does not hold exactly one matching implementation, or `Validate` throws. No default Strategy is loaded instead (flow 4.a). |
| `RecordStrategy` | Analysis | The default Strategy: instrument once, run once, read the recording. `TraceMode` is `naive`. |
| `TraceBuilder` | Analysis | Pure. Matches each `exit` or `threw` to its `enter` by call id, not by thread, because an `async` call can end on another thread. When a call ends more than once, e.g. an iterator enumerated twice, keeps the end with the earliest timestamp. Sorts the calls by start timestamp, then log id, then per-thread number, and numbers them as `callIndex`. Numbers the threads that started a call in the order of their first call. Copies a call's type arguments to `typeArguments`. Adds the declared type to a top-level `null`. Writes `skipped` for a `captureId` that has no value. Leaves out `exit` and `outcome` when the Strategy's `Recorded` says so. Translates the references in findings to `callIndex` and `threadId`. |
| `RunSummaryBuilder` | Analysis | Pure. Builds `run.json`: `schemaVersion`, `language` (`dotnet`), `targets[]`, `typeNames`, `traceMode`, `recorded`, `counts.calls`, `status`, `error` and `createdAt`, the time the analysis stage started. `targets[]` lists every requested Target method with its signature as the User wrote it, also when validation failed; a method that was not resolved has `captured: []`. `traceMode` and `recorded` come from the Strategy, and are left out, like `counts`, when there is no Strategy or no trace. |
| `InstrumentationService` | Instrumentation | Implements `IInstrumentation` from the classes below. Kills any Target process it started that is still running when the stage ends. |
| `AssemblyInspector` | Instrumentation | Reads the assembly with Mono.Cecil, converts each signature into Mono.Cecil's form, resolves every Target method and field, binds the fields to the Target methods that can read them (see [Inputs](#inputs)), and reports **all** missing ones at once (flow 3.a). A generic Target method resolves to its open definition. For an `async` or iterator method, it also finds the compiler-generated state machine type from the method's `AsyncStateMachine`, `IteratorStateMachine` or `AsyncIteratorStateMachine` attribute. It keeps each method's metadata token, so that Mono.Cecil types never reach `Core`. |
| `Weaver` | Instrumentation | `Enter(targetId, typeArguments, values)` returns a call id, which is passed to `Exit(callId, values)` and `Threw(callId, values, exception)`. The values are the arguments, then the bound fields. A value that cannot be boxed is not passed, and the Recorder writes it as `skipped` with its declared type (`UNSUPPORTED`): a `ref`, `out` or `in` parameter, a ref struct such as `Span<T>`, a pointer or a `TypedReference`. Per method shape: <ul><li>**Ordinary:** `Enter` at the start. The body is wrapped in two nested protected blocks. The inner one has an exception filter that stores the exception in a local and returns `false`, so it never catches the exception. The outer one has a `fault` block, which runs after the method's own `finally` blocks and calls `Threw` with the stored exception. So the exception handling of the Target application is unchanged, and the exit snapshot shows the state after the `finally` blocks. Every `ret` leaves to one exit block after the protected blocks, which calls `Exit`.</li><li>**Generic** (method or type): the open definition is woven once. Values are boxed with `box !T`/`box !!T`, and the call's type arguments are passed with `ldtoken !T`/`!!T` and `Type.GetTypeFromHandle`. Fields of a generic type are referenced through the instantiation of the Target method's own type, or of the base type it derives from.</li><li>**`async`:** `Enter` runs in the kick-off method, which still holds the arguments, and the call id is stored in a field added to the state machine before `Start`. In `MoveNext`, `Exit` runs before the builder's `SetResult` and `Threw` before `SetException`. The exit is recorded when the task completes, possibly on another thread. A task that never completes leaves the call unfinished.</li><li>**Iterator:** `Enter` runs in the stub, and the call id is stored in a field added to the iterator; `GetEnumerator` copies it when it creates a new enumerator. `Exit` runs when `MoveNext` returns `false` or `Dispose` is called before the end, and `Threw` when `MoveNext` throws, through the same filter and `fault` blocks. A call enumerated more than once ends more than once; `TraceBuilder` keeps its earliest end. An iterator that is never enumerated leaves the call unfinished.</li></ul> The woven code adds no synchronization: no lock and no write to a shared static field; the call id lives in a local or in the added field. It writes new symbols, so that the `.pdb` matches the rewritten assembly. |
| `ApplicationDeployer` | Instrumentation | Copies the Target application to `.dotreplay/instrumented/`, replaces the woven assembly, and loads the Recorder through `DOTNET_STARTUP_HOOKS`, so that `deps.json` stays unchanged also for applications with NuGet dependencies. |
| `TargetProcessRunner` | Instrumentation | Starts `dotnet <assembly>` with an argument list (no shell), waits up to the timeout, and kills the whole process tree when the timeout fires or the cancellation is requested. |
| `RecordingReader` | Instrumentation | Merges the per-thread recording files into one `Recording`. Each file is already in start order, so they are merged without loading them whole; the first `maxCalls` calls in start order and their ends are kept. Drops a last line that was cut off by a kill. Reports whether there is a `start` event, i.e. whether the Recorder loaded. |

#### Recorder runtime

`DotReplay.Recorder.dll` runs inside the Target application, so it depends only on the .NET base class library, never on `Core` or a NuGet package whose version could clash with the Target application's.

| Class | Responsibility |
| --- | --- |
| `StartupHook` | Loaded by `DOTNET_STARTUP_HOOKS` before `Main`. Reads its configuration from `DOTREPLAY_*` environment variables (recording folder, value limits, `maxCalls`; never secrets). It then removes these variables and `DOTNET_STARTUP_HOOKS` from the process environment, so that child processes of the Target application are not recorded. Writes the `start` event and installs the process markers. Because it is already loaded, the woven references to the Recorder resolve without `deps.json`. |
| `CallRecorder` | The methods the woven code calls: `Enter` (which also takes the call's generic type arguments), `Exit` and `Threw`. Each serializes its snapshot at once, so later changes to an object do not change it. Each catches every exception of its own, so the Recorder never throws into the Target application: a value that fails is written as `skipped`, and an event that cannot be written is lost. After a thread has entered `maxCalls` calls, `Enter` writes one `callLimit` event and records no further calls on that thread; it checks only the thread's own counter. |
| `ThreadLog` | One append-only JSON Lines file per thread (`[ThreadStatic]` writer), flushed after every event. The file is named by a log id, a `Guid` created when the log is opened, because managed thread ids are reused after a thread ends. A call id is the log id and a per-thread counter. Every `enter`, `exit` and `threw` event has a timestamp from `Stopwatch.GetTimestamp()`, which reads the clock without any shared variable. No lock, no `Interlocked` and no shared counter is used, so the Recorder adds no ordering between threads (see the sharpdetect Strategy). |
| `ValueSerializer` | Turns .NET values into contract values by reflection, building on the Mono.Cecil experiment. It reads fields only and never runs code of the Target application, such as a property getter, `ToString` or a user-defined enumerator. Arrays are read directly. Only the concrete collection types of `System.Collections`, `System.Collections.Generic` and `System.Collections.Concurrent` are enumerated, not types derived from them; if the enumeration throws, e.g. because another thread changed the collection, the value is written as `skipped`. Any other `IEnumerable`, e.g. a user type or the result of a LINQ query or an iterator, is recorded as an object by its fields. It applies `ValueLimits`: a value beyond them, and every value after the first `maxValues` of a snapshot, is written as `truncated` (`TRUNCATED`). A value it cannot serialize is written as `skipped` (`UNSUPPORTED`). Its reflection caches are per thread. |
| `ProcessMarkers` | Writes a `processExit` event on `AppDomain.ProcessExit`, and an `unhandled` event with the exception type and message on `AppDomain.UnhandledException`. |

The Recorder shares no mutable state between threads: its configuration and recording folder are set by `StartupHook` before `Main` and only read afterwards.

Recording events: `start` (written by `StartupHook` before `Main`), `thread` (managed thread id and name, at a thread's first `enter`), `enter` (with the call's type arguments and timestamp), `exit` and `threw` (with the call id and timestamp, written on the thread where the call ends), `callLimit`, `processExit` and `unhandled`. The recording is written while the Target application runs, so a crash or a kill keeps everything up to the last flushed event.

`RecordStrategy` decides the run end from the process and the markers, checking these in order:

- **`Cancelled`:** the User cancelled, and the process tree was killed (`CANCELLED`).
- **Recorder not loaded:** there is no `start` event, so nothing could be recorded. `RecordStrategy` throws `InstrumentationException` (`INSTRUMENTATION_FAILED`).
- **`TimedOut`:** the timeout fired, and the process tree was killed (`TIMEOUT`).
- **`Crashed`:** there is an `unhandled` event, or there is no `processExit` event, e.g. a fatal runtime error or a kill from outside (`TARGET_CRASHED`).
- **`Completed`:** otherwise, whatever the exit code. Many applications exit with a non-zero code on purpose. The exit code is printed to the standard output.

#### Output

`run.json`:

- `targets[i].targetId` is `i`, in the order of `--method`, and `signature` is the method as the User wrote it. `captured` lists the arguments, then the bound fields; it is `[]` for a method that was not resolved (flow 3.a). An argument without a name in the metadata is named `arg<position>`, and two fields with the same name are written `Type.field`.
- `traceMode` is the Strategy's `TraceMode`, and `recorded` is the Strategy's `Recorded`: `{ "exit": true, "outcome": true }` for `record`.
- `status` is `ok` when the stage ended without an error: the output is `COMPLETE`, or `PARTIAL` only because the `maxCalls` limit was reached (flow 5.f). It is `failed`, with `error` set to `"<CODE>: <message>"`, when the stage ended with an error, also when the output is `PARTIAL` (`TIMEOUT`, `TARGET_CRASHED`, `CANCELLED`).

`trace.json`:

- Every value has `type`, as the contract requires, also a `null`, `skipped` or `truncated` value: the runtime type of the value, or its declared type when there is no value (for a captured argument or field, its type in `captured`).
- Every call has `target`. A call that threw has an `exit` snapshot and `outcome: threw`. A call that did not finish has `exit: null` and no `outcome`.
- A run that recorded no calls has an empty `calls` array. It is valid, and test generation makes an empty Test suite from it.
- `threads[]` is always written by `record` and lists the threads that started a call: `nativeId` is the managed thread id as text, and `name` is the thread's name at its first call. Managed thread ids are reused, so two threads can have the same `nativeId`, but never the same `threadId`. Every call has `thread`: the thread that entered it.
- `typeArguments`: an optional object on calls of generic methods and of methods of generic types, e.g. `{ "type": [{ "name": "T", "type": "System.Int32" }], "method": [{ "name": "U", "type": "System.String" }] }`. `type` lists the type arguments of the method's declaring type, those of its outer types first, and `method` lists those of the method. Both are in the order of the generic parameters in the metadata, so two type parameters with the same name do not clash. The tests need it to repeat the call. `captured.type` stays the declared type (`T`). The key is a DotReplay addition, which readers of contract v1 ignore.
- `findings` (O1, concurrency Strategies only): a list of findings of kind `deadlock` or `dataRace`, as designed in the SharpDetect experiment, except that each finding carries its own `detector` label, which the experiment wrote once at the top level. They refer to `threadId` and `callIndex`. The key is a DotReplay addition, which contract v1 allows, and the only one for findings. If the contract later adds its own `findings` key, DotReplay has to follow it.

Backend-private files in the Session directory:

- `.dotreplay/target.json`: the assembly path and the source folder, which the later stages need. The application arguments are not stored (R18).
- `.dotreplay/instrumented/` and `.dotreplay/recording/`: working folders, removed at the end of the stage, also after a failure (R33).

The stage first removes the files of an earlier run (R33). Then `trace.json` is written before `run.json`, each atomically (temporary file, then rename), and the controller writes the Manifest last (R28).

#### Failures

This section describes who raises each error and value marker of [errors.md](errors.md) in the analysis stage, and what each one writes.

| Code | Raised by | Manifest | `run.json` | `trace.json` | Exit code |
| --- | --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS` | `Cli` | not written | not written | not written | 1 |
| `MISSING_TARGET_APPLICATION` | `AnalysisStage` | `FAILED` | `failed` | not written | 1 |
| `MISSING_TARGET_METHODS` | `AssemblyInspector` | `FAILED` | `failed` | not written | 1 |
| `INVALID_STRATEGY` | `StrategyLoader` | `FAILED` | `failed` | not written | 1 |
| `INSTRUMENTATION_FAILED` | `Weaver`, `ApplicationDeployer`, or `RecordStrategy` when there is no `start` event → `AnalysisStage` | `FAILED` | `failed` | not written | 1 |
| `STRATEGY_FAILED` | `AnalysisStage`, for any other exception from `Strategy.Run` | `FAILED` | `failed` | not written | 1 |
| `TIMEOUT` | `TargetProcessRunner` → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| `TARGET_CRASHED` | `RecordingReader` markers → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| `CANCELLED` | `Cli` (Ctrl+C) → `TargetProcessRunner` → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 130 |
| `SESSION_DIRECTORY_ERROR` | `SessionDirectory` | `FAILED`, if it can be written | `failed`, if it can be written | not written | 1 |
| `INTERNAL_ERROR` | `AnalysisStage`, or `Cli` outside the stage | `FAILED` | `failed`, if raised in the stage | not written | 1 |
| `maxCalls` reached (no error code) | `CallRecorder`, `RecordingReader` → `AnalysisStage` | `PARTIAL` | `ok` | the first `maxCalls` calls | 0 |
| value markers `UNSUPPORTED`, `TRUNCATED` | `ValueSerializer`, `CallRecorder` | `COMPLETE` | `ok` | written | 0 |

Configuration errors write nothing, because the Session directory may not be known yet. The exit code is 1 for a configuration error or a `FAILED` stage, 130 for `CANCELLED`, and 0 otherwise, as in [errors.md](errors.md) and the postconditions of [pipeline_run.md](use-cases/pipeline_run.md). For `PARTIAL`, the error code and message are still printed to the standard error output. Every error is printed as `Error: <CODE>: <message>`.

#### Limitations and open points

- **Single assembly:** Target methods and fields must be in the main assembly given by `--assembly`, so methods in the other assemblies of the Target application cannot be targeted yet.
- **Values not recorded:** the values of `ref`, `out` and `in` parameters, of ref structs such as `Span<T>`, of pointers and of `TypedReference` are written as `skipped` (`UNSUPPORTED`).
- **Methods that cannot be targeted:** constructors and static constructors; property, indexer and event accessors; operators; finalizers; local functions; lambdas and anonymous methods; explicit interface implementations. The tuple shorthand `(int,string)` cannot be written in a signature.
- **Uncaught exceptions:** an exception that nothing catches ends the process before the `fault` block runs, so its call is recorded as unfinished. The `unhandled` event still names the exception (`TARGET_CRASHED`).
- **Child processes:** processes started by the Target application are not recorded, because `StartupHook` removes its environment variables.
- **Generic, `async` and iterator methods** are designed above and are implemented in the milestone "Analysis of .NET-specific constructs; list of unsupported ones". That milestone also verifies async iterators (`IAsyncEnumerable<T>`), designed like iterators, and `ValueTask` and custom async method builders, which are woven through their builder's `SetResult` and `SetException` like `Task`.
- **Startup hook:** loading the Recorder through `DOTNET_STARTUP_HOOKS` is to be verified in M2. The fallback is to add the Recorder to the copied `deps.json`.
- **BCL code inside the Recorder:** reflection, `Guid.NewGuid` and file writes may synchronize internally. This is to be verified in O1 with the probe of the SharpDetect experiment: two threads that do not overlap and write a field without a lock. The race must still be reported on the instrumented Target application.
- **Probe effect:** recording slows every call, so the interleaving of threads can differ from a run without instrumentation. It can only be kept small (R14).
- **Start order:** calls that start on different threads at nearly the same time are ordered only as precisely as the timestamp. Such calls are concurrent, so either order is valid.
- **Start-up time (R15):** the Target application is woven again on every run. Caching the instrumented copy is left to O2.
- **Value encoding:** how enums and integers too large for JSON numbers are written is not specified yet.
- **Test running:** a Test suite that no longer compiles, e.g. after the User changed a signature, has no own error code and is reported as `INTERNAL_ERROR`.