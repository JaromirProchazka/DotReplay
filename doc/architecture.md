# Architecture

## Overview

DotReplay is a modular monolith: one CLI program built from modules with explicit, tested boundaries. It consists of a Back-end API, a controller, stages, a model and shared modules:

- **Back-end API (public interface).** The `dotreplay` CLI with its commands, options, exit codes and error codes, and the versioned file formats of the Session directory (R9, R26, R28). Users and other programs use DotReplay only through it. Nothing inside DotReplay depends on any particular client. The file formats follow version 1 of the shared [Auto Debugger contract](https://github.com/norilanda/debug-infra-gentests/tree/develop/vs-code-extension/contract), as of upstream commit `e2d15b2`: `run.json`, `trace.json`, `tests.json` and `results.json`. That version records several Target methods per run (`targets[]`), an optional thread table (`threads[]`) and a `timeout` test result. DotReplay adds what the contract allows: its own `manifest.json`, the backend-private `.dotreplay/` folder, a `typeArguments` key on the calls of generic Target methods in `trace.json`, and, for the concurrency Strategies (O1), a `findings` key in `trace.json`.
  - `dotreplay [options]`: the full run ([pipeline_run.md](use-cases/pipeline_run.md), R6).
  - `dotreplay analyze [options]`: the analysis stage.
  - `dotreplay generate-tests --run-dir <dir> [options]`: the test generation stage.
  - `dotreplay run-tests --run-dir <dir> [--test <testId>]… [--test-timeout <s>]`: the test running stage, as the contract defines it; `--test-timeout` is an optional DotReplay addition.
- **Controller.** Part of the `Cli` host module. Each stage command names one stage, and the controller calls that stage and nothing else. Around that call it parses the configuration, keeps secrets in memory, maps failures to error codes and writes the Manifest. It never decides which stage runs next. That decision belongs to whoever calls the CLI. The one exception is the full run, which the contract expects: it calls the three stages in a fixed order and stops after the first `FAILED` stage or a cancelled (`CANCELLED`) test generation or test running; after a cancelled analysis it goes on with the calls recorded so far, e.g. of a long-running Target application. It decides whether to run the next stage only from the stage reports, never from the content of a stage's output. At the end it writes a next-step hint for the User to the Manifest and to the standard output. The full run with this hint is the mode that R6 asks for.
- **Stages.** Analysis, test generation and test running, one for each use case. Each stage is a separate module. Stages do not know about each other. Each reads its input from the model and writes its output to the model (R10, R11, R23).
- **Model.** The Session directory, which is the file part of the Back-end API.
- **Shared modules.** They are not stages, so using them does not break R23.
  - `Core`: the data formats of the Session directory (schemas, value model, readers and writers), the stage interface with its error codes, and the Strategy API, versioned by the major version of the `Core` assembly. It is used by all modules.
  - `Instrumentation`: the Mono.Cecil weaver, the recorder runtime and a process runner with timeouts. Only the `Cli`, the composition root, references it (see [Structure](#structure)). The `Cli` passes it on through `Core` interfaces: to the Analysis stage, and through it to the Strategy, as `IInstrumentation`; to the Running stage only its process runner, as `IProcessRunner`, because the contract's `run-tests` must not need the instrumentation used for recording.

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
  CUSTOM --> CORE
  CLI --> GEN
  CLI --> RUN
  CLI -- "constructs" --> INS
  AN -. "loads one Strategy" .-> CUSTOM
  GEN -. "selects one generator" .-> GENS
  Stages --> CORE
  INS --> CORE
  CORE --> MODEL
```

The System is a modular monolith with a dispatching controller. The controller, in the `Cli` module, calls the stage modules (analysis, test generation, test running), which are mutually decoupled: no stage module references another. The stages write their outputs as JSON files in the Session directory (the model) through the `Core` writers. Any Back-end API client can use these outputs. The analysis stage runs one swappable Strategy, selected by the Run configuration or a command-line flag. The Analysis module creates the built-in Strategy or loads the custom one. Solid arrows are compile-time dependencies, and dotted arrows are run-time choices: loading a custom Strategy and selecting a built-in test generator.

`Cli` depends on `Instrumentation` only as the composition root: it constructs one `TargetProcessRunner` and, when the analysis runs, one `InstrumentationService` on top of it, and passes them to the stages as `IProcessRunner` and `IInstrumentation` of `Core` (see [Controller](#controller)). The analysis stage passes its `IInstrumentation` on to the Strategy in `AnalysisContext`. So no stage and no Strategy references `Instrumentation`, and all of them use the same instances.

The **test generation stage has swappable test generators**. They are built into the Generation module behind one interface. The run configuration or a command-line flag selects one generator per run, as it selects the strategy in analysis. The default generator is exhaustive combinatorial testing (R31, could R32). The temporal trace-based and LLM-based generators of the Java Auto-debugger can be added in O2. A concurrency generator produces tests from the findings of the concurrency strategies (R8, R30, O1). It runs in addition to the selected generator whenever the analysis output contains findings. The contract lists each call in the `callIndices` of at most one test, so the test of a Finding lists the calls of that Finding, and the tests of the selected generator leave those calls out; a test left with no calls has `callIndices: []`. Unlike strategies, generators are not loaded from user assemblies: every strategy writes the common format (R24), so the built-in generators can read the output of any strategy, including a custom one.


## Swappable strategies

The default **record strategy** simply records the traces of the target methods, as the Java Auto-debugger does. It runs the instrumented target application once, without influencing it. For every call of a target method, it records the argument values and the selected fields at the entry and at the exit, together with the outcome of the call.

A **sharpdetect strategy** uses SharpDetect for testing concurrent applications in O1, as a swappable built-in Strategy. SharpDetect itself captures only primitive values and object IDs, not complex values, so it is used only for concurrent applications. In the M1 experiment, SharpDetect found a deadlock and a data race. Its findings, joined with the values recorded by the Mono.Cecil recorder, were enough to generate one test per bug. Each test fails on the buggy code and passes on the fixed code. This holds under the following conditions:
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
  - The analysis stage removes every file DotReplay owns in the Session directory except the Manifest: `run.json`, `trace.json`, `tests.json`, `results.json`, the test project in `tests/` and `.dotreplay/`.
  - The test generation stage removes `tests.json`, `results.json`, both copies of the test project (`tests/` and `.dotreplay/tests/`) and `counts.tests` in `run.json`.
  - The test running stage replaces only the results of the tests it runs and keeps the other results, as the contract's `run-tests` requires.
- **The Manifest belongs to the controller.** Right before it calls a stage's `Validate` or `Fail`, the controller removes the Manifest entries that the stage's output replaces; a removal that fails is only a warning (see `ManifestRecorder` under [Controller](#controller)).
- **Only files DotReplay owns are removed.** Any other file in the Session directory is left alone; in `tests/`, DotReplay owns only the files of the [Generated test project](#generated-test-project). A file that cannot be removed ends the stage with `SESSION_DIRECTORY_ERROR`.
- **At its end**, also after a failure, the stage removes its working folders. A working folder that cannot be removed, e.g. because a killed process still holds a file, is reported as a warning on the standard error output and is removed at the start of the next run.

Configuration errors are found before any stage starts, so they write and remove nothing. The one exception is `INVALID_ARGUMENTS` of `run-tests` when `--run-dir` names an existing directory: as the contract requires, it is written as the top-level `error` of `results.json` (see [errors.md](errors.md)).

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
| `--output-dir` | `outputDir` | The Session directory. Required. It must not be the folder of `--assembly` or lie inside it. It is not checked to be a Session directory: the analysis removes every file DotReplay owns there (see [Stages](#stages)) and writes `run.json` and the Manifest there, also when validation fails, e.g. after a typo in `--assembly`. So it removes the User's edits in `tests/`, or the `*Test.cs` files of a folder `tests/` that is not DotReplay's. | |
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
  CLI -- "constructs" --> INS
  STAGE -- "IInstrumentation.Resolve" --> INSP
  REC -- "IInstrumentation" --> INS
  STAGE --> TB
  STAGE --> RSB
  RUNR -- "starts" --> APP
  RECDLL -. "runs inside" .-> APP
  APP -- "per-thread recording files" --> READ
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
  ST->>SD: remove the files of an earlier run (R33), write .dotreplay/target.json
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

When validation fails (flows 2.a, 3.a and 4.a), `AnalysisStage.Validate` removes the files of an earlier run (R33), writes `run.json` with status `failed` through `RunSummaryBuilder`, and then throws a `StageError`. `AnalysisStage.Run` also writes `run.json` with status `failed` and throws a `StageError` for the errors that keep no output (flows 5.d and 5.e). Both methods turn any unexpected exception into `INTERNAL_ERROR` in the same way (flow \*.c). The Cli turns a `StageError` into the standard error output, the Manifest and the exit code; it never writes `run.json`. `Validate` is short and does not watch the cancellation, as in [Test Running](#test-running). `Run` checks it before it runs the Strategy, so a Ctrl+C during a validation that passes ends the stage with `CANCELLED` and no calls. It checks it again before its final writes, i.e. before it builds and writes its output: if the User cancelled by then, the stage reports `CANCELLED` with the calls returned, whatever the `RunEnd`.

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

`IProcessRunner` and `IInstrumentation` are defined in `Core` and implemented in `Instrumentation`:

```csharp
public interface IProcessRunner
{
    TargetRun Run(ProcessLaunch launch, TimeSpan timeout, CancellationToken cancellation);
        // kills the process tree when the timeout fires or the cancellation is requested;
        // throws InstrumentationException when the process cannot start
}

public interface IInstrumentation : IProcessRunner
{
    ResolvedTargets Resolve(TargetApplication application,
                            IReadOnlyList<MethodSignature> methods, IReadOnlyList<string> fields);
    InstrumentedApplication Instrument(TargetApplication application,
                                       IReadOnlyList<TargetMethod> targets,
                                       RecordingSettings settings, string directory);
        // its Launch already carries the DOTREPLAY_* environment of the Recorder
    Recording Read(string recordingDirectory, int maxCalls);
}
```

Through `IInstrumentation`, `Instrument`, `Run` and `Read` throw `InstrumentationException` when the instrumentation fails (`INSTRUMENTATION_FAILED`); its message carries the text of the exception that caused it, never an application argument (R18). `Resolve` throws it when Mono.Cecil cannot read the assembly, and `AnalysisStage` reports that as `MISSING_TARGET_APPLICATION` (flow 2.a).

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

`AnalysisPlan` can only be created by `Validate`, so `Run` never sees an input that was not validated. Other `Core` types: `StageError(ErrorCode, message)`, `StageReport(StageStatus, ErrorCode?, message?)`, `ValueLimits(MaxDepth, MaxElements, MaxStringLength, MaxValues)`, `RecordingSettings(ValueLimits Limits, int MaxCalls)`, `RecordedFields(Exit, Outcome)`, `InstrumentationException`, and `MethodSignature`. `MethodSignature` is a value object that parses the signature format of [Inputs](#inputs), e.g. `Ns.Type.Method(int,string)` or `Ns.Box<T>.Put(T)`, keeps the text as the User wrote it, and resolves C# aliases, as `MethodSpec` and `TypeNames` did in the Mono.Cecil experiment.

#### Types

The other `Core` types of the interfaces above are immutable records, except the two exceptions, which are classes:

- `TargetApplication(AssemblyPath, Arguments, SourceFolder?, WorkingFolder)`: the full path of `--assembly`, the application arguments, kept in memory only (R18), the full path of `--source`, and the current directory of the analysis command, in which the Target application runs. Read from `.dotreplay/target.json`, it has no arguments.
- `TargetMethod(TargetId, Signature, MetadataToken, Captured)`: a resolved Target method, with its `MethodSignature`, the metadata token that `AssemblyInspector` keeps, and its `captured` entries of `run.json` (`captureId`, `kind`, `name`, `type`), a field also with its metadata token. `ResolvedTargets(Targets, Missing)` holds the resolved ones in `--method` order, and a message for each missing method or field (flow 3.a).
- `InstrumentedApplication(Launch, RecordingDirectory)`: how to start the woven copy, and the folder the Recorder writes to. `ProcessLaunch(Arguments, WorkingFolder, Environment)`: the arguments after `dotnet`, the folder the process runs in, and the environment variables set on top of DotReplay's own. `TargetRun(ExitCode, TimedOut, Cancelled)`: the exit code, and whether the timeout fired or the cancellation was requested by the time the process ended.
- `Recording(Calls, Threads, Started, ProcessExited, Unhandled?, CallLimitReached)`: what `RecordingReader` read: the calls and their threads, whether there is a `start` and a `processExit` event, the exception type and message of an `unhandled` event, and whether there is a `callLimit` event or calls beyond the first `maxCalls` were cut.
- `RecordedCall(Id, TargetId, StartTimestamp, TypeArguments?, Entry, Ends)`: one `enter` event, with its `CallId(LogId, Number)`, i.e. the log id of the thread that entered the call and its per-thread number, and the entry snapshot by `captureId`. `Ends` holds every `exit` and `threw` event with that call id, each as `RecordedEnd(Outcome, Timestamp, Exit)`: `returned`, or `threw` with the exception type and message, and the exit snapshot. It is empty for a call that did not finish. `RecordedThread(LogId, ManagedThreadId, Name?)` is a `thread` event.
- `Finding(Kind, Detector, Calls, Threads)` (O1): a `deadlock` or `dataRace` with its `detector` label; it refers to calls by `CallId` and to threads by log id. O1 adds the other keys of the SharpDetect experiment's design.
- `StrategyOptions(Values)`: the `--strategy-option` pairs, keys and values as text. `StrategyException(Message)`: thrown by a Strategy's `Validate`; its message becomes that of `INVALID_STRATEGY`. `InstrumentationException(Message, Cause?)`: thrown as described above.
- `ContractValue`: the contract's value model (`value.schema.json`), one record per `kind`: `primitive`, `string`, `null`, `object`, `array`, `text`, `ref`, `cycle`, `truncated` and `skipped`. `TypeArguments(Type, Method)`: the `typeArguments` of a call, as two lists of `TypeArgument(Name, Type)`.
- `TraceFile` and `RunFile`: the contract's models of `trace.json` and `run.json`, which `TraceBuilder` and `RunSummaryBuilder` build and `SessionDirectory` reads and writes.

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
    +Run(launch, timeout, cancellation) TargetRun
  }
  class IInstrumentation {
    <<interface>>
    +Resolve(application, methods, fields) ResolvedTargets
    +Instrument(application, targets, settings, directory) InstrumentedApplication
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
  IProcessRunner <|-- IInstrumentation
  IProcessRunner <|.. TargetProcessRunner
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
| `AnalysisStage` | Analysis | Validates the request in the order of the use case, removes the files of an earlier run (R33), writes `.dotreplay/target.json`, runs the Strategy, maps `RunEnd` and `CallLimitReached` to the stage status, or reports `CANCELLED` when the User cancelled before its final writes, and writes `trace.json` and `run.json`, also the failed `run.json` of an error. |
| `StrategyLoader` | Analysis | Returns a validated Strategy. Built-in catalog: `record`. `sharpdetect`, `interleaving` and `fuzzing` are named for O1; until they exist, selecting them gives `INVALID_STRATEGY` ("not available"). A custom Strategy is loaded in its own `AssemblyLoadContext` with an `AssemblyDependencyResolver`, which shares `Core` with the host, so that `IAnalysisStrategy` is the same type on both sides. Before it loads any type, it reads which `Core` version the assembly references. `INVALID_STRATEGY` when the file is missing, the load fails, the assembly references a `Core` of another major version (the message names both versions), the assembly does not hold exactly one matching implementation, or `Validate` throws. A Strategy built against a newer minor version of `Core` is not rejected by this check; it can fail to load, or fail when it uses a member that the host's `Core` lacks. No default Strategy is loaded instead (flow 4.a). |
| `RecordStrategy` | Analysis | The default Strategy: instrument once, run once, read the recording. `TraceMode` is `naive`. `CallLimitReached` is that of the `Recording`. |
| `TraceBuilder` | Analysis | Pure. Takes each call's end from its `Ends`, which `RecordingReader` matched to the `enter` by call id, not by thread, because an `async` call can end on another thread. When a call ends more than once, e.g. an iterator enumerated twice, keeps the end with the earliest timestamp. Sorts the calls by start timestamp, then log id, then per-thread number, and numbers them as `callIndex`. Numbers the threads that started a call in the order of their first call. Copies a call's type arguments to `typeArguments`. Adds the declared type to a top-level `null`. Writes `skipped` for a `captureId` that has no value. Leaves out `exit` and `outcome` when the Strategy's `Recorded` says so. Translates the references in findings to `callIndex` and `threadId`. |
| `RunSummaryBuilder` | Analysis | Pure. Builds `run.json`: `schemaVersion`, `language` (`dotnet`), `targets[]`, `typeNames`, `traceMode`, `recorded`, `counts.calls`, `status`, `error` and `createdAt`, the time the analysis stage started. `targets[]` lists every requested Target method with its signature as the User wrote it, also when validation failed; a method that was not resolved has `captured: []`. `traceMode` and `recorded` come from the Strategy, and are left out, like `counts`, when there is no Strategy or no trace. |
| `InstrumentationService` | Instrumentation | Implements `IInstrumentation` from the classes below, on the `TargetProcessRunner` that the `Cli` gives it, and wraps their expected failures (a file that cannot be read, copied or written, or a method that cannot be woven) in an `InstrumentationException`. Kills any Target process it started that is still running when the stage ends. |
| `AssemblyInspector` | Instrumentation | Reads the assembly with Mono.Cecil, converts each signature into Mono.Cecil's form, resolves every Target method and field, binds the fields to the Target methods that can read them (see [Inputs](#inputs)), and reports **all** missing ones at once (flow 3.a). A generic Target method resolves to its open definition. For an `async` or iterator method, it also finds the compiler-generated state machine type from the method's `AsyncStateMachine`, `IteratorStateMachine` or `AsyncIteratorStateMachine` attribute. It keeps the metadata token of each method and bound field, so that Mono.Cecil types never reach `Core`. |
| `Weaver` | Instrumentation | `Enter(targetId, typeArguments, values)` returns a call id, which is passed to `Exit(callId, values)` and `Threw(callId, values, exception)`. The values are the arguments, then the bound fields. A value that cannot be boxed is not passed, and the Recorder writes it as `skipped` with its declared type (`UNSUPPORTED`): a `ref`, `out` or `in` parameter, a ref struct such as `Span<T>`, a pointer or a `TypedReference`. Per method shape: <ul><li>**Ordinary:** `Enter` at the start. The body is wrapped in two nested protected blocks. The inner one has an exception filter that stores the exception in a local and returns `false`, so it never catches the exception. The outer one has a `fault` block, which runs after the method's own `finally` blocks and calls `Threw` with the stored exception. So the exception handling of the Target application is unchanged, and the exit snapshot shows the state after the `finally` blocks. Every `ret` leaves to one exit block after the protected blocks, which calls `Exit`.</li><li>**Generic** (method or type): the open definition is woven once. Values are boxed with `box !T`/`box !!T`, and the call's type arguments are passed with `ldtoken !T`/`!!T` and `Type.GetTypeFromHandle`. Fields of a generic type are referenced through the instantiation of the Target method's own type, or of the base type it derives from.</li><li>**`async`:** `Enter` runs in the kick-off method, which still holds the arguments, and the call id is stored in a field added to the state machine before `Start`. In `MoveNext`, `Exit` runs before the builder's `SetResult` and `Threw` before `SetException`. The exit is recorded when the task completes, possibly on another thread. A task that never completes leaves the call unfinished.</li><li>**Iterator:** `Enter` runs in the stub, and the call id is stored in a field added to the iterator; `GetEnumerator` copies it when it creates a new enumerator. `Exit` runs when `MoveNext` returns `false` or `Dispose` is called before the end, and `Threw` when `MoveNext` throws, through the same filter and `fault` blocks. A call enumerated more than once ends more than once; `TraceBuilder` keeps its earliest end. An iterator that is never enumerated leaves the call unfinished.</li></ul> The woven code adds no synchronization: no lock and no write to a shared static field (only `CallRecorder` writes its call total); the call id lives in a local or in the added field. It writes new symbols, so that the `.pdb` matches the rewritten assembly. |
| `ApplicationDeployer` | Instrumentation | Copies the folder of the Target application's assembly, with its subfolders, to `.dotreplay/instrumented/`, replaces the woven assembly, and loads the Recorder through `DOTNET_STARTUP_HOOKS`, so that `deps.json` stays unchanged also for applications with NuGet dependencies. Its `ProcessLaunch` starts the copy in the `WorkingFolder` of the `TargetApplication`, so that relative paths resolve as without DotReplay; `AppContext.BaseDirectory` still differs. |
| `TargetProcessRunner` | Instrumentation | Implements `IProcessRunner`. Starts `dotnet` with the arguments of a `ProcessLaunch` (for the analysis, the Target application's assembly and arguments) as an argument list (no shell), in its `WorkingFolder`, with its `Environment` and with DotReplay's standard input, output and error. It waits up to the timeout, and kills the whole process tree when the timeout fires or the cancellation is requested. A process that cannot start is an `InstrumentationException` with the text of the start error. |
| `RecordingReader` | Instrumentation | Merges the per-thread recording files into one `Recording`. Each file is already in start order, so they are merged without loading them whole; the first `maxCalls` calls in start order and their ends are kept. Drops a last line that was cut off by a kill. Reports whether there is a `start` event, i.e. whether the Recorder loaded, and sets `CallLimitReached` when a file has a `callLimit` event or calls beyond the first `maxCalls` were cut. |

#### Recorder runtime

`DotReplay.Recorder.dll` runs inside the Target application, so it depends only on the .NET base class library, never on `Core` or a NuGet package whose version could clash with the Target application's.

| Class | Responsibility |
| --- | --- |
| `StartupHook` | Loaded by `DOTNET_STARTUP_HOOKS` before `Main`. Reads its configuration from `DOTREPLAY_*` environment variables (recording folder, value limits, `maxCalls`; never secrets). It then removes these variables and `DOTNET_STARTUP_HOOKS` from the process environment, so that child processes of the Target application are not recorded. Writes the `start` event and installs the process markers. Because it is already loaded, the woven references to the Recorder resolve without `deps.json`. |
| `CallRecorder` | The methods the woven code calls: `Enter` (which also takes the call's generic type arguments), `Exit` and `Threw`. Each serializes its snapshot at once, so later changes to an object do not change it. Each catches every exception of its own, so the Recorder never throws into the Target application: a value that fails is written as `skipped`, and an event that cannot be written is lost. `Enter` reads a call total shared by all threads. Below `maxCalls`, it writes the total plus one at once and then records the call; otherwise it writes one `callLimit` event and records no further calls on that thread. The total is read and written plainly, with no lock, `Interlocked`, `volatile` or memory barrier, so updates can be lost when threads race and more than `maxCalls` calls can be recorded; `RecordingReader` keeps exactly the first `maxCalls`. |
| `ThreadLog` | One append-only JSON Lines file per thread (`[ThreadStatic]` writer), flushed after every event. The file is named by a log id, a `Guid` created when the log is opened, because managed thread ids are reused after a thread ends. A call id is the log id and a per-thread counter. Every `enter`, `exit` and `threw` event has a timestamp from `Stopwatch.GetTimestamp()`, which reads the clock without any shared variable. No lock and no `Interlocked` is used, and the call total of `CallRecorder` is the only shared mutable variable, so the Recorder adds no ordering between threads (see the sharpdetect Strategy). A file stays open until the process ends or the writer of an ended thread is finalized; every event is already flushed. |
| `ValueSerializer` | Turns .NET values into contract values by reflection, building on the Mono.Cecil experiment. It reads fields only and never runs code of the Target application, such as a property getter, `ToString` or a user-defined enumerator. Arrays are read directly. Only the concrete collection types of `System.Collections`, `System.Collections.Generic` and `System.Collections.Concurrent` are enumerated, not types derived from them; if the enumeration throws, e.g. because another thread changed the collection, the value is written as `skipped`. Any other `IEnumerable`, e.g. a user type or the result of a LINQ query or an iterator, is recorded as an object by its fields. It applies `ValueLimits`: a value beyond them, and every value after the first `maxValues` of a snapshot, is written as `truncated` (`TRUNCATED`). A value it cannot serialize is written as `skipped` (`UNSUPPORTED`). As the contract requires, an integer outside ±(2^53 − 1) and a non-finite float (`NaN`, `±Infinity`) are written as strings, and a `char` as a one-character string. Its reflection caches are per thread. |
| `ProcessMarkers` | Writes a `processExit` event on `AppDomain.ProcessExit`, and an `unhandled` event with the exception type and message on `AppDomain.UnhandledException`. |

The Recorder shares no mutable state between threads except the call total: its configuration and recording folder are set by `StartupHook` before `Main` and only read afterwards.

Recording events: `start` (written by `StartupHook` before `Main`), `thread` (managed thread id and name, at a thread's first `enter`), `enter` (with the call's type arguments and timestamp), `exit` and `threw` (with the call id and timestamp, written on the thread where the call ends), `callLimit`, `processExit` and `unhandled`. The recording is written while the Target application runs, so a crash or a kill keeps everything up to the last flushed event.

`RecordStrategy` decides the run end from the process and the markers, checking these in order:

- **`Cancelled`:** the User cancelled before the process ended, and the process tree was killed if it still ran (`CANCELLED`).
- **Recorder not loaded:** there is no `start` event, so nothing could be recorded, e.g. because the .NET host failed before the Recorder loaded. `RecordStrategy` throws `InstrumentationException` with the exit code (`INSTRUMENTATION_FAILED`).
- **`TimedOut`:** the timeout fired, and the process tree was killed (`TIMEOUT`).
- **`Crashed`:** there is an `unhandled` event, or there is no `processExit` event, e.g. a fatal runtime error or a kill from outside (`TARGET_CRASHED`).
- **`Completed`:** otherwise, whatever the exit code. Many applications exit with a non-zero code on purpose. The exit code is printed to the standard output.

#### Output

Type names in `run.json` and `trace.json`, whether read with Mono.Cecil or by reflection, are C# full names without aliases: `.` also between nested types, the type arguments in `<>` after the type they belong to and separated by `,` (`Ns.Outer<System.Int32>.Inner`, unlike Mono.Cecil's full name), C# array brackets (`System.Int32[]`, `System.Int32[,]`), `System.Nullable<System.Int32>` for `int?`, and a generic parameter by its name (`T`). A `ref`, `out` or `in` parameter has the type it refers to, and a Target method's `signature` stays as the User wrote it.

`run.json`:

- `targets[i].targetId` is `i`, in the order of `--method`, and `signature` is the method as the User wrote it. `captured` lists the arguments, then the bound fields; it is `[]` for a method that was not resolved (flow 3.a). An argument without a name in the metadata is named `arg<position>`, and two fields with the same name are written `Type.field`.
- `traceMode` is the Strategy's `TraceMode`, and `recorded` is the Strategy's `Recorded`: `{ "exit": true, "outcome": true }` for `record`.
- `typeNames` maps each type name used in the run to its short name, if that differs: the C# alias (`int`), else the part after the last `.` outside `<>`, with type arguments and array elements shortened alike, e.g. `System.Collections.Generic.List<System.Int32>` → `List<int>` and `System.Int32[]` → `int[]`.
- `status` is `ok` when the stage ended without an error, otherwise `failed`, with `error` set to `"<CODE>: <message>"`. The `run.json` column of [Failures](#failures) lists each case.

`trace.json`:

- Every value has `type`, as the contract requires, also a `null`, `skipped` or `truncated` value: the runtime type of the value, or its declared type when there is no value (for a captured argument or field, its type in `captured`).
- Every call has `target`. A call that threw has an `exit` snapshot and `outcome: threw`. A call that did not finish has `exit: null` and no `outcome`.
- A run that recorded no calls has an empty `calls` array. It is valid, and test generation makes an empty Test suite from it.
- `threads[]` is always written by `record` and lists the threads that started a call: `nativeId` is the managed thread id as text, and `name` is the thread's name at its first call. Managed thread ids are reused, so two threads can have the same `nativeId`, but never the same `threadId`. Every call has `thread`: the thread that entered it.
- `typeArguments`: an optional object on calls of generic methods and of methods of generic types, e.g. `{ "type": [{ "name": "T", "type": "System.Int32" }], "method": [{ "name": "U", "type": "System.String" }] }`. `type` lists the type arguments of the method's declaring type, those of its outer types first, and `method` lists those of the method. Both are in the order of the generic parameters in the metadata, so two type parameters with the same name do not clash. The tests need it to repeat the call. `captured.type` stays the declared type (`T`). The key is a DotReplay addition, which readers of contract v1 ignore.
- `findings` (O1, concurrency Strategies only): a list of findings of kind `deadlock` or `dataRace`, as designed in the SharpDetect experiment, except that each finding carries its own `detector` label, which the experiment wrote once at the top level. They refer to `threadId` and `callIndex`. The key is a DotReplay addition, which contract v1 allows, and the only one for findings. If the contract later adds its own `findings` key, DotReplay has to follow it.

Backend-private files in the Session directory:

- `.dotreplay/target.json`: the assembly path, the source folder and the folder the Target application runs in, which the later stages need. `Run` writes it first, before the Strategy runs. The application arguments are not stored (R18).
- `.dotreplay/instrumented/` and `.dotreplay/recording/`: working folders (R33).

`.dotreplay/target.json`, `trace.json` and `run.json` are written atomically (temporary file, then rename), in the order shown under Flow (R28).

#### Failures

This section describes who raises each error and value marker of [errors.md](errors.md) in the analysis stage, and what each one writes.

| Code | Raised by | Manifest | `run.json` | `trace.json` | Exit code |
| --- | --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS` | `Cli` | not written | not written | not written | 1 |
| `MISSING_TARGET_APPLICATION` | `AnalysisStage`, also when `AssemblyInspector` cannot read the assembly | `FAILED` | `failed` | not written | 1 |
| `MISSING_TARGET_METHODS` | `AssemblyInspector` | `FAILED` | `failed` | not written | 1 |
| `INVALID_STRATEGY` | `StrategyLoader` | `FAILED` | `failed` | not written | 1 |
| `INSTRUMENTATION_FAILED` | `Weaver`, `ApplicationDeployer`, `TargetProcessRunner` or `RecordingReader` through `InstrumentationService`, or `RecordStrategy` when there is no `start` event → `AnalysisStage` | `FAILED` | `failed` | not written | 1 |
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

- **Single assembly:** Target methods and fields must be in the main assembly given by `--assembly`, so methods in the other assemblies of the Target application cannot be targeted yet.
- **Values not recorded:** the values of `ref`, `out` and `in` parameters, of ref structs such as `Span<T>`, of pointers and of `TypedReference` are written as `skipped` (`UNSUPPORTED`).
- **Methods that cannot be targeted:** constructors and static constructors; property, indexer and event accessors; operators; finalizers; local functions; lambdas and anonymous methods; explicit interface implementations. The tuple shorthand `(int,string)` cannot be written in a signature.
- **Uncaught exceptions:** an exception that nothing catches ends the process before the `fault` block runs, so its call is recorded as unfinished. The `unhandled` event still names the exception (`TARGET_CRASHED`).
- **Child processes:** processes started by the Target application are not recorded, because `StartupHook` removes its environment variables.
- **Generic, `async` and iterator methods** are designed above and are implemented in the milestone "Analysis of .NET-specific constructs; list of unsupported ones". That milestone also verifies async iterators (`IAsyncEnumerable<T>`), designed like iterators, and `ValueTask` and custom async method builders, which are woven through their builder's `SetResult` and `SetException` like `Task`.
- **Startup hook:** loading the Recorder through `DOTNET_STARTUP_HOOKS` is to be verified in M2. The fallback is to add the Recorder to the copied `deps.json`.
- **BCL code inside the Recorder:** reflection, `Guid.NewGuid`, file writes and the enumeration of some concurrent collections, e.g. `ConcurrentBag<T>`, whose locks the Target application's threads also take, may synchronize internally. This is to be verified in O1 with the probe of the SharpDetect experiment: two threads that do not overlap and write a field without a lock. The race must still be reported on the instrumented Target application, and the sharpdetect Strategy must drop a report of the race on the call total of `CallRecorder` itself.
- **Probe effect:** recording slows every call, so the interleaving of threads can differ from a run without instrumentation. It can only be kept small (R14).
- **Start order:** calls that start on different threads at nearly the same time are ordered only as precisely as the timestamp. Such calls are concurrent, so either order is valid.
- **Start-up time (R15):** the Target application is woven again on every run. Caching the instrumented copy is left to O2.
- **Forms of the Target application (R19):** only a framework-dependent `.dll` for .NET 8 on x64, run with `dotnet`, is addressed, and nothing checks the form. Self-contained, single-file, ReadyToRun and x86 applications, and other target frameworks, are not; a `net8.0` test project cannot reference an assembly of a newer framework.
- **Copy of the Target application (R18):** `.dotreplay/instrumented/` holds a copy of the Target application's folder, possibly with configuration files that contain secrets. It is a working folder, removed at the end of the stage; if it cannot be removed, the warning says that it may hold secrets, and the next analysis removes it.
- **Memory:** `StrategyResult` and `TraceBuilder` hold every recorded call in memory: up to `maxCalls` calls, each with an entry snapshot and the exit snapshots of its ends, each of up to `maxValues` values.
- **Value encoding:** how enums are written is not specified yet.
- **Test running:** a Test suite that no longer builds, e.g. after the User changed a signature, cannot be run: test running reports `TEST_BUILD_FAILED` with the build errors (see [Test Running](#test-running)). After a changed signature, the User starts a new full run.

### Test Generation

This section implements the [test_generation.md](use-cases/test_generation.md) use case.

> **NOTE:** This section specifies how the stage is built. It covers R4, R12 (in part), R13, R22, R26, R28, R30, R31 and R33. For R30, the stage accepts `threads` and `findings`. R8 (O1) and R32 are left open.
>
> In the full run, the design reproduces the Calculator output of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay).

#### Inputs

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--run-dir` | | The Session directory. Required. The full run uses `--output-dir` instead. It is not checked to be a Session directory: if it exists, test generation removes its `tests.json`, `results.json` and both copies of the test project, and the Manifest is written into it, also when validation fails. | |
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
  subgraph GEN["Generation"]
    STAGE["GenerationStage"]
    READER["AnalysisOutputReader"]
    RES["TargetResolver"]
    EXH["ExhaustiveGenerator"]
    CONC["ConcurrencyGenerator (O1)"]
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
  STAGE --> EXH
  STAGE -.-> CONC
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

Generation references only `Core` and Roslyn (`Microsoft.CodeAnalysis.CSharp`), not `Instrumentation`. Roslyn reads the Target application's metadata, and the compile check needs Roslyn anyway. The generators are built in (see [Structure](#structure)), so `ITestGenerator` lives in Generation, not in `Core`. The dotted arrow is O1.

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
  ST->>RD: 1. Read(run.json, trace.json)
  RD-->>ST: targets and CombinationSpaces
  ST->>RS: 1. Resolve(target.json, targets)
  RS-->>ST: TestableTargets
  ST-->>CLI: GenerationPlan
  CLI->>ST: Run(plan)
  ST->>SD: remove the outputs of an earlier test generation (R33)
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
    TargetResolver resolver, IReadOnlyList<ITestGenerator> generators,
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

`GenerationPlan` can only be created by `Validate`. `TestableTarget` is a Target method of `run.json` (its `targetId`, `MethodSignature` and `captured`) with what `TargetResolver` finds out about it. `LimitReport(CombinationsLeftOut, CallsWithoutTest)` holds what the limit leaves out, for the `PARTIAL` message (see Output); the stage adds the calls of removed tests. The stage uses these `Core` types:

- `SessionDirectory`. It also reads the calls of `trace.json` one at a time, and writes `tests.json` one test at a time into a temporary file.
- `TargetApplication`, read from `.dotreplay/target.json`.
- `MethodSignature`.
- `ContractValue`, the contract's value model.
- `StageError` and `StageReport`.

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
  ITestGenerator <|.. ExhaustiveGenerator
  ITestGenerator <|.. ConcurrencyGenerator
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
| `GenerationStage` | <ul><li>Validates in the order given under Flow.</li><li>Removes the outputs of an earlier test generation (R33).</li><li>Runs the concurrency generator (O1), then the selected generator.</li><li>Passes their tests in batches through `TestCodeWriter` and `CompileChecker` to `TestProjectWriter`, and writes the outputs.</li><li>Reports `PARTIAL` when the limit left combinations out or a test was removed.</li><li>Writes the failed `run.json` of an error.</li></ul> |
| `AnalysisOutputReader` | Reads `run.json`, then `trace.json` call by call, never the whole file at once. <ul><li>Checks `schemaVersion` 1, `language` `dotnet`, the contract's rules 1, 2, 3 and 9, and `counts.calls` (rule 7). A violation is `INVALID_ANALYSIS_OUTPUT`.</li><li>Replaces a `ref` that points into another captured value of the same snapshot by a copy of that object, so that each value stands alone.</li><li>Groups the calls by Target method and `typeArguments`, and builds one `CombinationSpace` per group from their entry snapshots.</li><li>Keeps `threads` and `findings` for the concurrency generator (R30).</li></ul> |
| `TargetResolver` | Resolves each Target method of `run.json` with Roslyn, in the assembly named by `.dotreplay/target.json`. It converts the signature with the same rules as `AssemblyInspector` of the analysis, and a shared test checks that both resolve it alike. It returns a `TestableTarget` with: <ul><li>whether the method is static, and whether the test project can access it;</li><li>its parameter modifiers and its return shape: value, `void`, `Task`/`ValueTask`, iterator or async iterator;</li><li>how to create the receiver: its parameterless constructor, else an uninitialized object; none for an abstract type or an interface;</li><li>each captured field: static, `readonly`, accessible.</li></ul> A missing assembly or Target method is `INVALID_ANALYSIS_OUTPUT`, and the User runs the analysis again. |
| `CombinationSpace` | Immutable. For one group, it holds the distinct entry values of each captured argument and field, in the order of their first call. Values are compared by content, with object `id`s renumbered. <ul><li>Combinations are numbered by their position in the product (a `BigInteger`); the first `captureId` varies slowest.</li><li>It also lists the positions of the recorded calls, with their `callIndex`.</li><li>An `out` parameter is not a dimension.</li></ul> |
| `ExhaustiveGenerator` | Exhaustive combinatorial testing (R31). <ul><li>Keeps the combinations of recorded calls of all Target methods first. Then it fills the rest of the `maxArgumentCombinations` limit with synthetic combinations, one Target method after another in `targetId` order.</li><li>If the recorded combinations alone exceed the limit, it keeps the first ones in `targetId` order, then product order.</li><li>It works out which positions to emit from the spaces, without walking the whole product, and emits each Target method's tests in product order.</li><li>A test's `callIndices` are the recorded calls with its combination, without the `ClaimedCalls`.</li></ul> |
| `ConcurrencyGenerator` | O1. One test per Finding, as in the SharpDetect experiment. It replays the Finding's calls on their threads, started together. A deadlock fails on a timeout, and a data race on a lost update. O1 decides where its tests go in `tests.json` and whether they count toward the limit. Until O1, the stage prints a warning that `findings` get no tests, and `threads` are not used (R8 open). |
| `TestNaming` | Pure. The `testId` is `<namespace>.<type>Test#Test<method>_Scenario<n>`. `<n>` is the combination's 1-based position in the product of its Target method. The part before `#` is the test class and the part after it the test method, so that test running can find the test. <ul><li>Nested types are joined with `_`, and a generic type gets its arity, e.g. `Box_1Test`.</li><li>The groups of a generic Target method follow one another in the order of their first call.</li><li>Overloaded Target methods of one type add the simple names of their parameter types, e.g. `TestAdd_Int32_Int32_Scenario1`. Every character that is not a letter, a digit or `_` becomes `_`. If two names still clash, the `targetId` is added.</li></ul> A `testId` depends only on its combination, so it also stays the same when the limit changes. This goes beyond rule 5. |
| `ValueRebuilder` | Pure. Turns a contract value into C# that creates it: <ul><li>a literal for a `primitive` or `string` value, also for one the contract writes as a string (a large integer, `NaN`, `±Infinity`, a `char`); an enum as a cast of its number; `null`;</li><li>arrays;</li><li>collections of `System.Collections`, `.Generic` and `.Concurrent`, filled through their add method;</li><li>objects, created like a receiver, with each recorded field set;</li><li>`ref` and `cycle`, which reuse the object already created.</li></ul> It returns a skip reason instead for a `skipped`, `truncated` or `text` value, an array with `length`, a missing snapshot key, a delegate and a reflection type. |
| `TestCodeWriter` | Pure. Writes one xUnit test method per `TestCase`. <ul><li>The test creates the receiver and the values, sets the captured fields, and calls the Target method once: directly when the test can access it, else through `ReplaySupport`.</li><li>It writes `[Fact(Skip = reason)]` when a value, a static `readonly` field or the receiver cannot be rebuilt.</li><li>A comment names the recorded calls the test reproduces, or says that it is synthetic, and gives the Target method's source line (R12).</li></ul> |
| `SourceLocator` | Finds the file and first line of each Target method in the portable `.pdb` next to the assembly. The path is relative to the source folder; without a source folder it is absolute. Without a `.pdb`, the comment has no source reference. |
| `CompileChecker` | Compiles a batch of tests together with `ReplaySupport.cs`, in memory with Roslyn, with the references and language version of the test project. <ul><li>Removes each test with a compile error and reports `TEST_COMPILE_ERROR` with its first error.</li><li>Compiles the batch again until it is clean.</li><li>An error outside a test method is a defect of the System (`INTERNAL_ERROR`).</li></ul> |
| `TestProjectWriter` | Appends each checked batch to the class files in the working folder `.dotreplay/generation/`, and writes `ReplaySupport.cs`, with the folder the Target application ran in, from `.dotreplay/target.json`, and the project file. At the end, it copies the project to `tests/`, where the files it does not own stay, and moves it to `.dotreplay/tests/`. |
| `RunSummaryUpdater` | Pure. Edits `run.json` as read. It changes only `counts.tests`, `status` and `error` (see Output), so that it keeps every key it does not know. |

#### Generated test project

Test generation writes the test project twice: to `.dotreplay/tests/`, which test running builds, and to `tests/`, a copy that the User can open and debug in an IDE. In `tests/`, DotReplay owns only the files below, which include every `*Test.cs` file directly in `tests/`, and keeps any other file, e.g. the `bin/` and `obj/` of an IDE. DotReplay never builds `tests/`, so edits there are not run by `run-tests`, and the next analysis or test generation removes them.

- **`DotReplay.GeneratedTests.csproj`:**
  - It targets `net8.0` and pins xUnit v2, the versions of DotReplay's own tests, which `CompileChecker` also uses: `xunit` 2.9.2, `xunit.runner.visualstudio` 2.8.2 and `Microsoft.NET.Test.Sdk` 17.11.1. xUnit v3 builds a test project as an executable with another runner API, which `XunitAdapter` does not use.
  - It references the Target application's assembly at its original path, and the other assemblies of its folder. So the next `run-tests` tests the User's rebuilt fix.
  - It sets no output folder. `run-tests` builds `.dotreplay/tests/` into `.dotreplay/build/`, with the intermediate files in `.dotreplay/build/obj/`, both given on the `dotnet build` command line; an IDE builds `tests/` into its own `bin/` and `obj/`.
- **`ReplaySupport.cs`:** helpers shared by the tests. They:
  - create an object, through its parameterless constructor or uninitialized;
  - set a field by reflection;
  - call a non-public method by reflection, and rethrow the original exception with `ExceptionDispatchInfo`, so that the test fails as it would with a direct call.

  The file also turns off parallel test execution, because tests set static fields. When the test assembly loads, a module initializer sets the current directory to the folder the Target application ran in during the analysis, if it still exists, so that relative paths resolve as in the recording.
- **`<namespace>.<type>Test.cs`:** one file per test class.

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
  - `testId`s are unique and stable (rule 5).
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

**Write order** is the one in the Flow diagram. The first removal covers the outputs listed in [Stages](#stages) (postcondition 2) and a working folder left by an earlier run. The tests go through a pipeline into `.dotreplay/generation/` (R22). The final writes happen also when the stage stops early, each atomically (`tests.json` by renaming its temporary file) except the copy in `tests/`, and the controller writes the Manifest last (R28).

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
- Values not rebuilt (skipped tests)
- **Identity:** two captured values that referred to the same object are rebuilt as two objects. A collection's comparer is not recorded, so the default one is used.
- **Static state:** captured static fields are set but not restored, and other static state is shared by the tests of one process. How tests are isolated is decided in Test Running.
- **Enums:** an enum is rebuilt as a cast of its number. This depends on the open point "Value encoding" of the analysis.
- **`async void` Target methods** cannot be awaited. Whether a later exception fails the test is to be verified in M2.
- **Shared frameworks:** the test project uses only `Microsoft.NETCore.App`. Target applications on ASP.NET Core or Windows Desktop are to be verified in M2.
- **NuGet:** building the test project restores the pinned xUnit packages. This needs network access or a local package cache.
- **References:** the test project and `CompileChecker` reference every `.dll` in the folder of the Target application's assembly. Native DLLs and copies of framework assemblies of other versions among them can break the build or the compile check.
- **Base directory:** in a test, `AppContext.BaseDirectory` is not the Target application's folder but that of the test host in `run-tests` (see the Test Running limitation "Test host start-up"), or the `bin/` of an IDE. It holds none of the Target application's other files, e.g. configuration files, so a Target method that reads such a file next to the application can behave differently than in the recording.
- **Compile check:** it compiles against the `net8.0` reference assemblies, and the build compiles against the SDK's. A test that passes the check but not the build fails in test running (see the analysis limitation "Test running").
- **R12:** the source reference is only a comment in the test source. Contract v1 has no key for it in `tests.json`, so whether the front end can use it is open.
- **R32:** no filter removes useless tests yet, and what makes a test useless is not defined.
- **Memory:** the distinct values of every captured argument and field are held in memory while the stage runs.

### Test Running

This section implements the [tests_run.md](use-cases/tests_run.md) use case.

> **NOTE:** This section specifies how the stage is built. It covers R5, R11, R20, R23, R26, R27, R28 and R33. The stage is the contract's `run-tests` command.
>
> In the full run, the design reproduces the Calculator `results.json` of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay), except `durationMs`. Every test runs in its own process, which settles the test generation's open point "Static state".

#### Inputs

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--run-dir` | | The Session directory. Required. The full run uses `--output-dir` instead. It is not checked to be a Session directory: if it exists, `results.json` and the Manifest are written into it, also when validation fails. | |
| `--test` (repeatable) | | A `testId` of the List of selected tests. Only `run-tests` takes it. | all tests |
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
  loop each selected test in tests.json order, until a crash or a cancellation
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

**Running the tests.** `Run` builds the test project and asks the test host, with the timeout, for the tests of the build (`List`). A selected test that the build lacks is reported with `TEST_BUILD_FAILED` (3.c). If `List` times out or crashes, the stage ends with `TEST_RUN_CRASHED` before any test ran. Then `Run` runs each selected test in its own test host process, one after another, in `tests.json` order. `TestHostRunner` decides the outcome in this order:

| Outcome of the test host | Result of the test | The stage |
| --- | --- | --- |
| It wrote its result file, however the process ended afterwards. | `passed`, `failed` or `skipped`, as the test host reports | continues |
| The User cancelled before the process ended, and the process tree was killed if it still ran (\*.a). | none; the earlier result is kept | stops with `CANCELLED` |
| The timeout fired, and `TargetProcessRunner` killed the process tree (3.b). | `timeout`, fault `TEST_TIMEOUT` | continues |
| It ended in any other way, e.g. by a `StackOverflowException` or `Environment.Exit` in the Target method (3.a). | `error` | stops with `TEST_RUN_CRASHED`; the tests not run keep their earlier results |

An empty Test suite is not built: the stage writes `results.json` with no results and reports `COMPLETE`. When tests timed out and nothing else went wrong, the `StageReport` is `PARTIAL` without an error code, so the exit code is `0`.

**Cancellation.** `Validate` is short and does not watch the cancellation. `Run` checks it at its start, before the build and before each test, and passes it to `TargetProcessRunner`, which kills the build or the test host. The results collected so far are written with the top-level `error`.

**Unexpected exceptions.** Any unexpected exception in the stage becomes `INTERNAL_ERROR`. An error that keeps no output (`FAILED`) writes the top-level `error` and keeps the earlier results, also when some tests already ran; their fresh results are dropped. An error that the Cli raises outside the stage, i.e. `INVALID_ARGUMENTS` when `--run-dir` names an existing directory, or `INTERNAL_ERROR`, is passed to `TestRunningStage.Fail`, which writes `results.json` in the same way. So the Cli itself never writes `results.json`.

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

`TestRunPlan` can only be created by `Validate`; it holds the run directory, the `TestSuite`, the selected tests, the resolved timeout and whether it was given. The stage uses these `Core` types:

- `SessionDirectory`. It reads `tests.json`, `results.json` and `.dotreplay/test-running.json`, and writes `results.json` and `.dotreplay/test-running.json` atomically.
- `ResultsFile`, the contract's model of `results.json`, with its entries `TestResult(TestId, TestStatus, DurationMs?, Message?, StackTrace?)` and `TestStatus { Passed, Failed, Error, Timeout, Skipped }`.
- `StageError` and `StageReport`.
- `IProcessRunner`, with its `ProcessLaunch` and `TargetRun` (see [Types](#types)), and `InstrumentationException` when a process cannot start. Here the arguments of a `ProcessLaunch` are `build …` and `exec …`.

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
    +Run(launch, timeout, cancellation) TargetRun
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
| `TestRunningStage` | Running | <ul><li>Validates in the order given under Flow, and resolves the timeout.</li><li>Removes a working folder left by an earlier run (R33); one that cannot be removed is `SESSION_DIRECTORY_ERROR`. Stores a given timeout in `.dotreplay/test-running.json`.</li><li>Builds the test project, checks that the build has every selected test, and runs the tests one by one. The result file of `List` is `.dotreplay/running/list.json`, and that of the `n`-th selected test `.dotreplay/running/<n>.json`.</li><li>Maps each outcome as the table under Flow says, and reports `PARTIAL` when a test timed out.</li><li>Writes `results.json` through `ResultsUpdater`, also the `error` of a failure.</li></ul> |
| `TestSuiteReader` | Running | Reads `tests.json`; a missing file is `MISSING_TEST_SUITE`. Checks only what test running needs: `schemaVersion` 1, a `tests` array, and that every `testId` is present, unique (rule 5) and of the form `<test class>#<test method>`. A violation is `INVALID_TEST_SUITE`. |
| `TestSelection` | Running | Pure. Returns all tests when the List of selected tests is empty, and otherwise the selected tests in `tests.json` order, each once. Reports every `testId` that is not in `tests.json` at once (`INVALID_TEST_LIST`). |
| `TestProjectBuilder` | Running | Runs `dotnet build` on `.dotreplay/tests/DotReplay.GeneratedTests.csproj` through `IProcessRunner`, with no timeout, into `.dotreplay/build/`, with the intermediate files in `.dotreplay/build/obj/`. The build is quiet, uses no build server and no node reuse, so that no process outlives the stage, and logs its errors to `.dotreplay/running/build.log`. It builds on every run, so the tests run against the Target application's assembly as it is now, e.g. with the User's fix. A build that fails, also one that cannot start, e.g. without a .NET SDK, is `TEST_BUILD_FAILED`, with the error lines of the log, with the exit code when the log is empty, or with the text of the `InstrumentationException` when the build cannot start. A build whose `TargetRun` is `Cancelled` throws `OperationCanceledException`, whatever its exit code. |
| `TestHostRunner` | Running | Starts one test host process per call through `IProcessRunner`, with the timeout: `dotnet exec --runtimeconfig <runtimeconfig.json> --depsfile <deps.json> <testHostPath> list …` or `… run …`, in `.dotreplay/build/`, with absolute paths, because the test assembly changes the current directory. Each call gets its own result file, so that a killed process cannot leave a result for another test. Turns the `TargetRun` and the result file into a `HostOutcome`, in the order of the table under Flow; this part is pure. A test host that cannot start is `INTERNAL_ERROR`. |
| `ResultsUpdater` | Running | Pure. Edits `results.json` as read, and changes only `results` and `error`. `WithResults` writes one result per test of `tests.json` that has one, in `tests.json` order: the fresh result, else the earlier one (rule 6). It sets `error.message` to `"<CODE>: <message>"` after an error and removes `error` otherwise. `WithError` keeps the earlier results as found and sets `error.message`. |

#### Test host

`DotReplay.TestHost.dll` runs inside the test host process, which loads the test assembly and, through it, the Target application. `TestHostRunner` starts it with the test project's `deps.json` and `runtimeconfig.json`, as `dotnet test` starts its own test host, so that the Target application's dependencies resolve as in the test project. It depends only on the .NET base class library and the xUnit runner library of the pinned xUnit version (`xunit.runner.utility` 2.9.2), which it loads from its own folder, never on `Core`, like the Recorder (see [Recorder runtime](#recorder-runtime)).

| Class | Responsibility |
| --- | --- |
| `HostProgram` | The entry point, with two modes. `list <test assembly> <file>` writes `{ "testIds": [ … ] }` with the `testId`s of all tests of the assembly. `run <test assembly> <testId> <file>` runs that one test and writes its result as one entry of `results.json`. It writes the file atomically and then ends with `Environment.Exit(0)`, also when the test failed, so that a thread the Target method left running does not keep the process alive. While the test runs, `Console.Out` and `Console.Error` go to `TextWriter.Null`, so that the Target application's output does not mix with DotReplay's. |
| `XunitAdapter` | Uses the runner API of the pinned xUnit version. It discovers the tests and names each one `<full name of the test class>#<test method>`. It runs the test whose class and method match, and maps xUnit's outcome: passed to `passed`; failed to `failed`, with `<exception type>: <message>` of the exception the test threw and xUnit's stack trace; skipped to `skipped`, with the skip reason. `durationMs` is xUnit's execution time. |

#### Output

**`results.json`:**

- One result per test of `tests.json` that has one, in `tests.json` order (rule 6). The tests that ran get fresh results, and the other tests keep their earlier results (postcondition 2).
- A test's Trace is the `message` and `stackTrace` of its result: the exception and the stack where the test failed. Contract v1 has no other key for it.
- The top-level `error` is `{ "message": "<CODE>: <message>" }` after any error of the stage. It is removed after a test running without an error, also one with `TEST_TIMEOUT` faults (postcondition 3).

| `status` | When | `durationMs` | `message` | `stackTrace` |
| --- | --- | --- | --- | --- |
| `passed` | the call returned | xUnit's | | |
| `failed` | the test threw, in the Target method or while rebuilding its values | xUnit's | `<exception type>: <message>` | xUnit's |
| `skipped` | the test is written `[Fact(Skip = reason)]` (see [Test Generation](#test-generation)) | | the reason | |
| `timeout` | fault `TEST_TIMEOUT` | the timeout | `TEST_TIMEOUT: Timed out after <n> s` | |
| `error` | the test host crashed during the test (`TEST_RUN_CRASHED`) | | `TEST_RUN_CRASHED: The test host ended with exit code <code> before the test finished.` | |

**Backend-private files:**

- `.dotreplay/test-running.json`: `{ "testTimeoutSeconds": <n> }`, the last timeout given to a test running. It is a setting, not an output of a run: test generation keeps it, test running does not remove it at its end, and the analysis removes it with `.dotreplay/` (R33).
- `.dotreplay/running/`: the stage's working folder, with the result files of the test hosts and `build.log`. One left by an earlier run is removed before the build, and it is removed at the end, also after a failure (R33).
- `.dotreplay/build/`: the build output of the test project in `.dotreplay/tests/`, with its intermediate files in `obj/`. Only DotReplay uses it. It is not a working folder of the stage, and it is kept, so that the next build is incremental.

**Messages.**
- The stage prints one line per test with its status to the standard output, and at the end the number of tests per status.
- Each `TEST_TIMEOUT` is printed as a warning to the standard error output.
- The `PARTIAL` message of the Manifest gives the number of tests that timed out, or, after `TEST_RUN_CRASHED` or `CANCELLED`, the number of selected tests that did not run.

**Write order.** Of the contract files, the stage writes only `results.json`: once, atomically, after the last test or the error (R28). The controller writes the Manifest last.

#### Failures

This section describes who raises each error and fault of [errors.md](errors.md) in the test running stage, and what each one writes. "Kept" means that `results.json` keeps the earlier results and gets the top-level `error`. When `--run-dir` does not exist, nothing is written.

| Code | Raised by | Manifest | `results.json` | Exit code |
| --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | `Cli` → `TestRunningStage.Fail` | `FAILED`, if `--run-dir` names an existing directory | kept, if `--run-dir` names an existing directory | 1 |
| `MISSING_TEST_SUITE` | `TestSuiteReader`, `TestRunningStage` | `FAILED` | kept | 1 |
| `INVALID_TEST_SUITE` | `TestSuiteReader` | `FAILED` | kept | 1 |
| `INVALID_TEST_LIST` | `TestSelection` | `FAILED` | kept | 1 |
| `TEST_BUILD_FAILED` | `TestProjectBuilder`, or `TestRunningStage` when the build lacks a selected test | `FAILED` | kept; the `error` gives the build errors or the missing tests | 1 |
| `TEST_RUN_CRASHED` | `TestHostRunner` → `TestRunningStage` | `PARTIAL` | the results so far, `error` for the crashed test if a test was running, and the top-level `error` | 1 |
| `CANCELLED` | `Cli` (Ctrl+C) → `TargetProcessRunner` or `TestRunningStage` | `PARTIAL` | the results so far and the top-level `error` | 130 |
| `SESSION_DIRECTORY_ERROR` | `SessionDirectory` | `FAILED`, if it can be written | kept, if it can be written | 1 |
| `INTERNAL_ERROR` | `TestRunningStage`, or `Cli` outside the stage through `TestRunningStage.Fail` | `FAILED` | kept | 1 |
| fault `TEST_TIMEOUT` | `TargetProcessRunner` → `TestHostRunner` | `PARTIAL` | the test as `timeout`, no top-level `error` | 0 |
| a test failed or was skipped (no error code) | `XunitAdapter` | `COMPLETE` | the result | 0 |

#### Limitations and open points

- **Start-up cost:** every test starts its own test host, by estimate about half a second (to be measured in M2), so a Test suite of 1000 tests runs for minutes.
- **Timeout:** it includes the start-up of the test host, so a test gets slightly less than the timeout. `List` has the same timeout, so a slow discovery ends with `TEST_RUN_CRASHED` (`PARTIAL`) before any test ran.
- **Static state:** in `run-tests`, every test starts with fresh static state; static state that was not captured has its initial value, not the value of the recorded run. In an IDE, the tests share one process, so their results can differ.
- **Crash:** a crash stops the run (3.a). The User reruns the tests that have no fresh result with `--test`.
- **Top-level `error`:** the contract describes it as "no test has a fresh result", but after `TEST_RUN_CRASHED` and `CANCELLED` it stands next to the fresh results of the tests that ran (3.a, \*.a), so a front end shows it on those tests too.
- **Setup failures:** a test whose setup fails, e.g. because `ReplaySupport` cannot find a non-public field or method renamed since the analysis, is reported as `failed`, not as `error`.
- **Traces:** a Trace is only the message and the stack trace. The test's console output and the values at the failure are not kept.
- **Test host start-up:** running `DotReplay.TestHost.dll` with the test project's `deps.json` and `runtimeconfig.json` is to be verified in M2, in particular from which folder the assemblies of the deps file and the xUnit runner library resolve.
- **SDK and NuGet:** the stage needs the .NET 8 SDK, and the build needs network access or a local package cache (see the test generation limitation "NuGet").
- **Build time:** the build has no timeout; only the User's cancellation stops it.
- **Concurrent commands:** two commands that write the same Session directory at the same time are not supported.

### Controller

This section implements the [pipeline_run.md](use-cases/pipeline_run.md) use case. It also implements the parts of the stage use cases that happen outside a stage:
- reading the command ([analysis.md](use-cases/analysis.md) 1, 1.a, 1.a.a and 1.b; [test_generation.md](use-cases/test_generation.md) 1.c; [tests_run.md](use-cases/tests_run.md) 1.b);
- the User's cancellation (\*.a);
- an unexpected failure outside a stage (\*.c);
- the exit code ([tests_run.md](use-cases/tests_run.md) postcondition 4).

> **NOTE:** This section specifies how the `Cli` module is built. It covers R6, R9, R17, R18, R20, R23, R25, R26, R28 and R33. Contract v1 specifies the command line of `run-tests` only. It expects a full run, but leaves its command to the backend.
>
> In the full run, the design reproduces the Calculator `manifest.json` of the mock in [`demo/mock_dotreplay/`](../demo/mock_dotreplay), with the `nextStep` key added.

#### Inputs

| Command | What it runs | Options | Run configuration |
| --- | --- | --- | --- |
| `dotreplay [options]` | The full run: the three stages in order | The options of [Analyses](#analyses), and `--max-argument-combinations`, `--generator` and `--test-timeout` | `--config` |
| `dotreplay analyze [options]` | The analysis stage | The options of [Analyses](#analyses) | `--config` |
| `dotreplay generate-tests --run-dir <dir> [options]` | The test generation stage | The options of [Test Generation](#test-generation) | no |
| `dotreplay run-tests --run-dir <dir> [--test <testId>]… [--test-timeout <s>]` | The test running stage | The options of [Test Running](#test-running) | no |
| `dotreplay --help` | Nothing: prints the usage and exits with `0` | `-h` or `--help` in the place of an option | |

**Command line.**

- The first token selects `analyze`, `generate-tests` or `run-tests`. A first token that is neither a command nor an option is an unknown command. Otherwise the command is the full run.
- Every other token is an option or the value that follows it. A value is the next token, taken as it is, even if it starts with `-`.
- An option is written `--name value` or `--name=value`, with the long names of the Inputs tables; only `-h` has a short form.
- A token in the place of an option that is not an option is reported by its position, not by its text, because it may be an application argument (R18).
- `--method`, `--strategy-option` and `--test` are repeatable. Any other option given twice keeps its last value.
- `--fields` is split at commas outside `<>`, `--args` at whitespace, and `--strategy-option` at its first `=`.
- Paths (`--assembly`, `--source`, `--output-dir`, `--run-dir`, `--strategy-assembly`, `--config`) are made absolute against the current directory.
- Defaults are those of the Inputs tables of the stages. `--test-timeout` has no default in the request; test running resolves it.

**Run configuration.** `--config <file>` names a JSON Run configuration, for the full run and `analyze` only.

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

**Validation order.** All of it happens before any stage starts:

1. `CommandLineParser` checks the command line. An unknown command or option, or a missing value, is `INVALID_ARGUMENTS`.
2. `RunConfigurationReader` checks the file:
   - A `--config` file that does not exist or cannot be read is `INVALID_ARGUMENTS`.
   - A file that is not valid JSON, is not an object, or has an unknown key or a value of the wrong JSON type is `INVALID_JSON`.
3. `RequestBuilder` merges the command line and the file, and checks:
   - **The required options:** `--assembly`, at least one `--method` and `--output-dir` for the full run and `analyze`, and `--run-dir` for the other commands. They are checked after the merge, and every missing one is reported at once: with `MISSING_REQUIRED_FIELDS` when `--config` was given, otherwise with `INVALID_ARGUMENTS`.
   - **The values, wherever they were given (`INVALID_ARGUMENTS`):**
     - a limit or timeout that is not a positive integer;
     - a Target method signature that `MethodSignature` cannot parse;
     - a `--strategy-option` without `=`;
     - a generator that the Generation module does not have;
     - a Session directory (`--output-dir`) that is the folder of `--assembly` or lies inside it, comparing the full paths folder by folder, ignoring case.

     Only the keys that the command uses are checked.

**Sensitive data (R18).** The application arguments live only in memory, in the `TargetApplication` of the `AnalysisRequest`. The Cli never writes them to a file or to the output, and no message contains them. The Run configuration file is only read.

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
  INV --> AN
  INV --> GEN
  INV --> RUN
  CLI --> CORE
```

`Cli` is the composition root.
- It references the three stage modules and `Core`. It references `Instrumentation` only to construct `InstrumentationService` and `TargetProcessRunner` (see [Structure](#structure)).
- `StageFactory` creates only the stages that a command calls. So `run-tests` never loads the recording instrumentation, as the contract requires, nor Roslyn.
- Through `Core`, the Cli reads `manifest.json`, `counts.tests` of `run.json` and `results.json`. In the Session directory it writes, and removes, only `manifest.json`.

#### Flow

The numbers are the steps of [pipeline_run.md](use-cases/pipeline_run.md).

```mermaid
sequenceDiagram
  participant P as Program
  participant C as Controller
  participant ST as Stage
  participant M as ManifestRecorder
  P->>C: Execute(args, the two tokens of CancellationSignal)
  C->>C: 1. CommandLineParser, RunConfigurationReader, RequestBuilder
  C->>M: generate-tests only: ReadAnalysisEntry
  C->>M: Remove(stage): the entries that its output replaces
  C->>ST: StageInvoker: Validate(request), then Run(plan, first token)
  ST-->>C: StageReport
  C->>M: Record(stage, report)
  C-->>P: ExitCodes.For(report)
```

The full run:

```mermaid
sequenceDiagram
  participant C as Controller
  participant AN as AnalysisStage
  participant GEN as GenerationStage
  participant RUN as TestRunningStage
  participant M as ManifestRecorder
  participant SD as SessionDirectory
  C->>C: 1. parse the command line and the Run configuration into Command.FullRun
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

**Configuration errors** (1.a.a, 1.b) end the command before any stage starts, with exit code `1`. Nothing in the Session directory is written or removed. The one exception is `INVALID_ARGUMENTS` of `run-tests` when the last `--run-dir` names an existing directory. There, the controller passes the error to `TestRunningStage.Fail` and records the test running as `FAILED`, as [Test Running](#test-running) requires.

**Requests.**
- Test generation gets the Manifest's analysis entry through `ManifestRecorder.ReadAnalysisEntry`, in `generate-tests` and in the full run alike (see [Test Generation](#test-generation)).
- The full run passes `--output-dir` as the `RunDirectory` of test generation and test running, and runs all tests.

**Stopping rule.**
- The full run stops after a stage whose report is `FAILED` (2.a, 3.a, \*.b, \*.c), or after a test generation with the code `CANCELLED` (\*.a).
- It goes on after any other `PARTIAL` (2.b, 3.b), also after an analysis with the code `CANCELLED` (2.b). `TEST_TIMEOUT` (4.b) and `TEST_RUN_CRASHED` (4.a) end the last stage anyway.
- The full run decides what to run only from the stage reports, never from the content of the outputs.
- A Manifest that cannot be written is only a warning (see `ManifestRecorder`), so it changes neither the stopping rule nor the exit code.
- After the last stage that ran, also after a stop, it writes the next-step hint (step 5).

**Cancellation** (2.b, \*.a).
- `CancellationSignal` keeps the process alive at every Ctrl+C. The first one cancels its `First` token, the second one its `Second` token; later ones change nothing.
- The controller never checks a token itself. It passes `First` to every stage, except that the full run passes `Second` to the stages after an analysis that reported `CANCELLED`. So the full run goes on with the calls recorded so far (2.b), and a second Ctrl+C stops it (\*.a).
- A cancelled token reaches the stage that runs, or the next one called, and that stage ends with `CANCELLED`, so the Manifest names it. The exceptions are the limitation "Ctrl+C in child processes", and a Ctrl+C during the final writes of a stage, i.e. after its last check of the cancellation: it ends the next stage called with `CANCELLED`, and no stage if there is none.

**Unexpected exceptions** (\*.c) become `INTERNAL_ERROR`. What is written depends on when the exception occurs:
- **Before the request is built:** the error is handled like `INVALID_ARGUMENTS` of `run-tests`.
  - `CommandLineParser.FindSessionDirectory` finds the last `--run-dir` on the command line, or `--output-dir` for `analyze` and the full run.
  - If it names an existing directory, the error goes to the stage's `Fail` (test generation, test running), and the stage is recorded as `FAILED`. For `analyze` and the full run, only the analysis entry is recorded.
  - Otherwise the error is only printed.
- **From the request until the stage's entry is recorded**, in the Cli or escaping from the stage that the controller is about to call or has called:
  - `StageInvoker` passes the error to the stage's `Fail` (test generation and test running), and the stage is recorded as `FAILED`.
  - The analysis stage has no `Fail`, so for it only the Manifest is written (see [Analyses](#analyses)).
- **After the last entry, while the hint is made:** the error is printed, the Manifest keeps its entries, and the exit code is that of the last stage.

**Write order.** Each stage writes its own files. The controller then writes the stage's Manifest entry, and the full run writes the hint last (R28). Every write of `manifest.json` is atomic.

#### Interface design

```csharp
public sealed class Controller(
    StageFactory stages, RunConfigurationReader configuration,
    ManifestRecorder manifest, ConsoleReporter console, string currentDirectory)
{
    public int Execute(IReadOnlyList<string> args, CancellationToken first, CancellationToken second);  // returns the exit code
}

public sealed record CommandLine(
    CommandName Name,                                    // FullRun, Analyze, GenerateTests, RunTests or Help
    IReadOnlyList<KeyValuePair<string, string>> Options); // long option names and their values, in order

public sealed record RunConfiguration(                   // one property per key; null: the key is absent
    string? Assembly, IReadOnlyList<string>? Methods, IReadOnlyList<string>? Fields,
    IReadOnlyList<string>? Args, string? Source, string? OutputDir,
    StrategySelection? Strategy, string? Generator,
    IReadOnlyDictionary<string, decimal> Numbers);       // timeoutSeconds, maxDepth, …, as written
                                                         // paths are absolute, against the file's folder

public abstract record Command
{
    public sealed record FullRun(AnalysisRequest Analysis, int MaxArgumentCombinations,
                                 string Generator, TimeSpan? TestTimeout) : Command;
    public sealed record Analyze(AnalysisRequest Request) : Command;
    public sealed record GenerateTests(string RunDirectory, int MaxArgumentCombinations,
                                       string Generator) : Command;     // the Controller adds the analysis entry
    public sealed record RunTests(TestRunRequest Request) : Command;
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
    TargetApplication Application,             // --assembly, --args (memory only, R18), --source, current directory
    IReadOnlyList<MethodSignature> Methods,    // --method, in the order given: targetId = position
    IReadOnlyList<string> Fields,              // --fields
    string OutputDirectory,                    // --output-dir
    StrategySelection Strategy,
    TimeSpan Timeout,                          // --timeout
    RecordingSettings Settings);               // the value limits and --max-calls

public sealed record StrategySelection(        // the input of StrategyLoader.Load
    string? Name,                              // a built-in name, or the type in Assembly;
                                               // null only with Assembly: its only Strategy
    string? Assembly,                          // --strategy-assembly; null: built in
    StrategyOptions Options);                  // --strategy-option, as text
```

The controller calls the stages only through the methods that [Analyses](#analyses), [Test Generation](#test-generation) and [Test Running](#test-running) define: `Validate`, `Run` and `Fail`. The Cli uses these `Core` types:

- `SessionDirectory`. It reads and writes `manifest.json`, reads `counts.tests` of `run.json` and reads `results.json`.
- `ManifestFile(Stages, NextStep)` and `ManifestEntry(StageReport Report, DateTimeOffset CompletedAt)`, the model of `manifest.json`.
- `StageName { Analysis, TestGeneration, TestRunning }`, with the Manifest keys `analysis`, `testGeneration` and `testRunning`.
- `StageReport`, `StageStatus { Complete, Partial, Failed }`, `StageError` and `ErrorCode`.
- `MethodSignature`, `TargetApplication`, `RecordingSettings`, `ValueLimits` and `StrategyOptions`.
- `ResultsFile`.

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
  class RequestBuilder {
    +Build(commandLine, configuration, generators, currentDirectory)$ Command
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
    +For(report)$ int
  }
  class StageFactory {
    +Analysis(session) AnalysisStage
    +Generation(session) GenerationStage
    +Running(session) TestRunningStage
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
| `Program` | The entry point. It creates: <ul><li>`CancellationSignal` and `ConsoleReporter`;</li><li>`RunConfigurationReader`;</li><li>`ManifestRecorder`, with `TimeProvider.System`;</li><li>`StageFactory`;</li><li>`Controller`, with `Environment.CurrentDirectory`.</li></ul> It then calls `Execute` and returns its exit code. |
| `CancellationSignal` | Handles `Console.CancelKeyPress`. It sets `Cancel` at every Ctrl+C, so that the process keeps running. The first Ctrl+C cancels its `First` token, the second its `Second` token; later ones change nothing. |
| `StageFactory` | Creates a stage with its collaborators for one `SessionDirectory`, only when the controller asks for it. It creates one `TargetProcessRunner`, and an `InstrumentationService` on it only for the analysis: <ul><li>`AnalysisStage`, with that `InstrumentationService`, `StrategyLoader` and `TimeProvider.System`;</li><li>`GenerationStage`, with `TargetResolver`, the generators (`ExhaustiveGenerator`) and `CompileChecker`;</li><li>`TestRunningStage`, with `TestProjectBuilder` and `TestHostRunner` on that `TargetProcessRunner`, and the path of `DotReplay.TestHost.dll` next to the Cli.</li></ul> It also gives the generator names, for `RequestBuilder`. |
| `CommandLineParser` | Pure. Splits the arguments into a `CommandLine`, with the syntax and the options under Inputs (`INVALID_ARGUMENTS`). `FindSessionDirectory` returns the last `--run-dir`, or `--output-dir` for `analyze` and the full run, even when other arguments are invalid. |
| `RunConfigurationReader` | Reads the `--config` file and checks: <ul><li>its JSON syntax;</li><li>that it is an object;</li><li>the keys and their JSON types (`INVALID_JSON`).</li></ul> It returns a `RunConfiguration`, with paths made absolute against the file's folder; numbers are kept as written, for `RequestBuilder` to check. A missing or unreadable file is `INVALID_ARGUMENTS`. |
| `RequestBuilder` | Pure. Merges the command line over the Run configuration, applies the defaults, checks the required options and the values as listed under Inputs, and builds the `Command` with its request. |
| `Controller` | Runs one command as the Flow describes: <ul><li>gets the stages from `StageFactory` and calls them through `StageInvoker`;</li><li>records each report with `ManifestRecorder`;</li><li>in the full run, stops by the stopping rule and writes the hint;</li><li>prints the errors with `ConsoleReporter`;</li><li>returns the exit code from `ExitCodes`.</li></ul> It never writes `run.json`, `results.json` or any other file a stage owns. |
| `StageInvoker` | Calls `Validate`, then `Run`, and turns their result into a `StageReport`: <ul><li>a returned report stays as it is;</li><li>a `StageError` with `CANCELLED` becomes `PARTIAL`;</li><li>a `StageError` with any other code becomes `FAILED`;</li><li>any other exception becomes `INTERNAL_ERROR`, which it passes to the stage's `Fail` when there is one. If `Fail` throws, the exception is dropped.</li></ul> |
| `ManifestRecorder` | Writes the Manifest through `SessionDirectory`, only into a Session directory that exists. <ul><li>`Record` sets the stage's entry from the report, with `completedAt` from the clock. It removes `nextStep`, which the stage's output made stale.</li><li>`Remove` runs right before the controller calls a stage's `Validate` or `Fail`, and removes the entries that the stage's output replaces (R33): the whole Manifest before the analysis; the entries of test generation and test running, and `nextStep`, before test generation; nothing before test running, which writes `results.json` only at its end. A removal that fails is a warning, like a failed write.</li><li>For the analysis, `Record` starts a new Manifest, because the analysis normally replaces every earlier output (R33).</li><li>An unreadable `manifest.json` is replaced by a new one, with a warning.</li><li>A write that fails is a warning, not an error. So it changes neither the stage's status nor the exit code; the contract's `run-tests` must end with `0` when the tests ran.</li></ul> |
| `NextStepAdvisor` | Pure. Builds the next-step hint from the reports of the full run, `counts.tests` of `run.json` and `results.json`, as the table under Output says. |
| `ExitCodes` | Pure. Maps the report of the last stage that ran to the exit code: `130` for `CANCELLED`; `1` for `FAILED` and `TEST_RUN_CRASHED`; `0` otherwise, also for `PARTIAL`. A configuration error and an `INTERNAL_ERROR` before the request is built are `1`, and `--help` is `0`. |
| `ConsoleReporter` | Writes the lines of the controller under Output: progress to the standard output, errors and warnings to the standard error output. It never writes the application arguments. |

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

- `stages` has one entry per stage that ran. An entry is replaced when its stage runs again, and removed by the controller as [Stages](#stages) says (R33).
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
| Test running reported `TEST_RUN_CRASHED` | inspect the tests with status `failed`, `timeout` or `error`, if any, and rerun the tests that have no result with `dotreplay run-tests --run-dir <dir> --test <testId>` | 4.a |
| Some tests have status `failed`, `timeout` or `error` | inspect their Argument values, fix the bug and rerun them with `dotreplay run-tests --run-dir <dir> --test <testId>`. The first 10 are listed, with their number | 5, 4.b |
| Otherwise | validate the bug fix, or choose other Target methods and start a new full run if the bug was not reproduced. Skipped tests are counted | 5 |

**Standard output and error.** Neither is part of the contract, and no client parses them.

- Standard output: a line when each stage starts and one with its status when it ends. At the end of a full run, `Next step: <hint>`. The stages add their own lines.
- Standard error: every error as `Error: <CODE>: <message>`, also the code of a `PARTIAL` report; warnings as `Warning: <message>`.
- After a configuration error, the line `Run 'dotreplay --help' for usage.`

**Exit codes**, as [errors.md](errors.md) defines them:

| Exit code | When |
| --- | --- |
| `0` | `--help`, or the last stage that ran is `COMPLETE` or `PARTIAL`, except as below |
| `1` | a configuration error, an `INTERNAL_ERROR` before the request is built, a `FAILED` stage, or `TEST_RUN_CRASHED` |
| `130` | `CANCELLED` |

#### Failures

This section describes who raises each error of [errors.md](errors.md) in the controller, and what each one writes. The errors of a stage are in that stage's Failures table; the controller records them in the Manifest and maps them to the exit code as above.

| Code | Raised by | Manifest | Session directory | Exit code |
| --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | `CommandLineParser`, `RunConfigurationReader`, `RequestBuilder` | not written | not changed | 1 |
| `INVALID_ARGUMENTS` of `run-tests` whose `--run-dir` names an existing directory | the same → `TestRunningStage.Fail` | test running `FAILED` | the top-level `error` of `results.json`; earlier results kept | 1 |
| `INVALID_JSON` | `RunConfigurationReader` | not written | not changed | 1 |
| `MISSING_REQUIRED_FIELDS` | `RequestBuilder` | not written | not changed | 1 |
| `CANCELLED` | `CancellationSignal` → the stage | the stage `PARTIAL` | as the stage's Failures table says | 130, unless the full run goes on after a cancelled analysis |
| `INTERNAL_ERROR` before the request is built | `Controller` → the stage's `Fail` | the stage `FAILED`, if `FindSessionDirectory` names an existing directory | as the stage's Failures table says for `INTERNAL_ERROR`, if that directory exists | 1 |
| `INTERNAL_ERROR` from the request until the stage's entry | `Controller`, `StageInvoker` → the stage's `Fail` | the stage `FAILED` | as the stage's Failures table says for `INTERNAL_ERROR` | 1 |
| `INTERNAL_ERROR` while the hint is made | `Controller` | entries kept, no `nextStep` | not changed | the last stage's |
| a Manifest that cannot be written or cleaned (a warning, no error code) | `ManifestRecorder` | not written, or stale entries kept | the stage's files as it wrote them | the stage's |

#### Limitations and open points

- **Cancellation:** only Ctrl+C is caught. A client that ends the process from outside gets no `CANCELLED` and no Manifest entry. The next run removes the working folders (R33), and every contract file is still whole, because it is written atomically. But a Target application, test host or build that DotReplay started keeps running and holds its files, and test running loses every fresh result, because it writes `results.json` only at its end. Killing a process tree, also at a timeout, misses the descendants whose parent has already ended.
- **Stuck stage:** a stage that does not end after its cancellation can only be killed from outside; a later Ctrl+C does not stop it.
- **Ctrl+C in child processes:** the console also delivers Ctrl+C to the Target application, the test host and `dotnet build`. They may end on their own before DotReplay's handler has run, so test running can end without `CANCELLED`, e.g. with `TEST_BUILD_FAILED` or `TEST_RUN_CRASHED`. The analysis ends with `CANCELLED` unless its Strategy throws another exception, because it checks the cancellation again before its final writes. How the child processes react is not specified.
- **Manifest write:** a Manifest that cannot be written or cleaned is only a warning with no error code, an exception to R26, so the stage's output stands without its entry, against R28, or beside stale entries, against R33.
- **Next-step hint:** it is English text for the User, so a front end cannot act on it without parsing it. It lists at most 10 tests.
- **Empty Test suite:** a Test suite left empty because `TEST_COMPILE_ERROR` removed every test, or because the analysis was cancelled before the Target application ran (a Ctrl+C during its validation), also gets the hint that no Target method was called. [pipeline_run.md](use-cases/pipeline_run.md) step 5 does not tell these cases apart.
- **Hint only after a full run:** `analyze`, `generate-tests` and `run-tests` write no hint, so R6 is met only by the full run.
- **Arguments with spaces:** `--args` is split at whitespace, so such an argument can be given only in the Run configuration.
- **`INTERNAL_ERROR` before the analysis runs:** its cleanup (R33) has not run, so the files of an earlier run stay beside a new Manifest that records only the analysis as `FAILED`, against [pipeline_run.md](use-cases/pipeline_run.md) postcondition 1.
- **Session directory of an early `INTERNAL_ERROR`:** before the request is built, the Session directory is looked up only on the command line. One given only in the Run configuration gets no Manifest entry.
- **Concurrent commands:** two commands on the same Session directory are not supported (see [Test Running](#test-running)).
