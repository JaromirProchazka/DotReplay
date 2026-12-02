# Architecture

## Overview

DotReplay is a modular monolith: one CLI program built from modules with explicit, tested boundaries. It consists of a Back-end API, a controller, stages, a model and shared modules:

- **Back-end API (public interface).** The `dotreplay` CLI with its commands, options, exit codes and error codes, and the versioned file formats of the Session directory (R9, R26, R28). Users and other programs use DotReplay only through it. Nothing inside DotReplay depends on any particular client. The file formats follow version 1 of the shared [Auto Debugger contract](https://github.com/norilanda/debug-infra-gentests/tree/develop/vs-code-extension/contract), as of upstream commit `e2d15b2`: `run.json`, `trace.json`, `tests.json` and `results.json`. That version records several Target methods per run (`targets[]`), an optional thread table (`threads[]`) and a `timeout` test result. DotReplay adds what the contract allows: its own `manifest.json`, the backend-private `.dotreplay/` folder, and, for the concurrency Strategies (O1), a `findings` key in `trace.json`.
  - `dotreplay [options]`: the full run ([pipeline_run.md](use-cases/pipeline_run.md), R6).
  - `dotreplay analyze [options]`: the analysis stage.
  - `dotreplay generate-tests --run-dir <dir>`: the test generation stage.
  - `dotreplay run-tests --run-dir <dir> [--test <testId>]…`: the test running stage, as the contract defines it.
- **Controller.** Part of the `Cli` host module. Each stage command names one stage, and the controller calls that stage and nothing else. Around that call it parses the configuration, keeps secrets in memory, maps failures to error codes and writes the Manifest. It never decides which stage runs next. That decision belongs to whoever calls the CLI (R23). The one exception is the full run, which the contract expects: it calls the three stages in a fixed order and stops after the first `FAILED` stage. It never chooses a step based on a stage's output. At the end it writes a next-step hint for the User to the Manifest and to the standard output (R6).
- **Stages.** Analysis, test generation and test running, one for each use case. Each stage is a separate module. Stages do not know about each other. Each reads its input from the model and writes its output to the model (R10, R11, R23).
- **Model.** The Session directory, which is the file part of the Back-end API.
- **Shared modules.** They are not stages, so using them does not break R23.
  - `Core`: the data formats of the Session directory (schemas, value model, readers and writers) and the stage interface with its error codes. It is used by all modules.
  - `Instrumentation`: the Mono.Cecil weaver, the recorder runtime and a process runner with timeouts. It is used only by the Analysis and Running stages.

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

The **test generation stage has swappable test generators**. They are built into the Generation module behind one interface. The run configuration or a command-line flag selects one generator per run, as it selects the strategy in analysis. The default generator is exhaustive combinatorial testing (R31, R32). The temporal trace-based and LLM-based generators of the Java Auto-debugger can be added in O2. A concurrency generator produces tests from the findings of the concurrency strategies (R8, R30, O1). It runs in addition to the selected generator whenever the analysis output contains findings. Unlike strategies, generators are not loaded from user assemblies: every strategy writes the common format (R24), so the built-in generators can read the output of any strategy, including a custom one.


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

1. **Validate.** The stage checks its input: the Run configuration for analysis, and the outputs of the earlier step, read from the model through `Core`, for generation and running. If the input is invalid or missing, the stage reports a documented error code (see [errors.md](errors.md)). Nothing else is run.
2. **Run.** The stage does its job and writes its result back to the model through `Core`. The controller then writes the Manifest, which marks the output as `COMPLETE`, `PARTIAL` or `FAILED`.

### Analyses

The interaction with this stage is described in the `doc/use-cases/analysis.md` use-case. 

> **NOTE:** This section specifies how the stage is built. It covers R1–R3, R7, R13, R16–R18, R21 and R24–R29. The design follows the two M1 experiments in [`demo/feasibility_experiment_mono_cecil/`](../demo/feasibility_experiment_mono_cecil) and [`demo/feasibility_experiment_sharpdetect/`](../demo/feasibility_experiment_sharpdetect), and fixes the gaps they left open: a call that throws, a crash or a timeout that loses the recording, a Recorder lock that hides data races, and the `deps.json` of the Target application.

#### Inputs

Every option can be given on the command line or as a key of the Run configuration file. Options on the command line override the file. The keys are new for the real System. The mock follows the Java Auto-debugger CLI, which allows only one method.

| Option | Run configuration key | Meaning | Default |
| --- | --- | --- | --- |
| `--assembly` | `assembly` | The Target application: its main `.dll`. Required. | |
| `--method` (repeatable) | `methods` | Target methods, e.g. `Com.Example.Calculator.Add(int,int)`. At least one is required. C# aliases (`int`) and full names (`System.Int32`) are both accepted. | |
| `--fields` | `fields` | Target variables as full names, e.g. `Com.Example.Account.balance`, separated by commas. | none |
| `--args` | `args` | The application arguments. They are passed to the process as an argument list and never written to a file (R18). | none |
| `--source` | `source` | The source folder of the Target application. The analysis stage only passes it on, for the source references in tests (R12). | none |
| `--output-dir` | `outputDir` | The Session directory. Required. | |
| `--strategy` | `strategy` | A built-in Strategy name, or in the file an object `{ "assembly": …, "type": …, "options": {…} }` (R25). | `record` |
| `--strategy-assembly` | `strategy.assembly` | The `.dll` of a custom Strategy. `--strategy` then names its type, if the assembly holds more than one. | |
| `--strategy-option key=value` (repeatable) | `strategy.options` | Options handed to the Strategy's `Validate`. | none |
| `--timeout` | `timeoutSeconds` | The longest time the Target application may run (R27). | 300 s |
| `--max-depth`, `--max-elements`, `--max-string-length` | `maxDepth`, `maxElements`, `maxStringLength` | Limits on captured values (R29). | 1000 |

The Java CLI options `--parameters`, `--static-method` and `--void-method` are dropped: Mono.Cecil reads the parameters, and whether a method is static or void, from the metadata.

Fields are bound to Target methods by their declaring type. A static field is captured on every Target method. An instance field is captured on the Target methods declared in its type, because it is read from `this`. A field that no Target method can read is reported as missing, with `MISSING_TARGET_METHODS`. Fields are part of the Target methods term ("methods and variables").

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
  ST->>S: 5. Run(context)
  S->>INS: Instrument, Run with timeout, Read recording
  S-->>ST: StrategyResult (calls, threads, findings, end)
  ST->>ST: 6. TraceBuilder, RunSummaryBuilder
  ST->>SD: write trace.json, then run.json (atomic)
  ST-->>CLI: StageReport
  CLI->>SD: write Manifest
```

When the Target application hangs or crashes (flows 5.b and 5.c), the run ends early, but the stage still writes what it has:

```mermaid
sequenceDiagram
  participant S as RecordStrategy
  participant R as TargetProcessRunner
  participant RD as RecordingReader
  participant ST as AnalysisStage
  S->>R: Run(launch, timeout)
  R->>R: timeout fires: kill the process tree
  R-->>S: TargetRun (timed out)
  S->>RD: Read(recording folder)
  RD-->>S: calls so far (a torn last line is dropped)
  S-->>ST: StrategyResult with End = TimedOut
  ST->>ST: trace.json with the calls so far, run.json status failed
  ST-->>ST: StageReport PARTIAL, TIMEOUT
```

The Cli turns a `StageError` into the standard error output, a `run.json` with status `failed`, the Manifest and the exit code. `AnalysisStage.Validate` only throws.

#### Interface design

The public Strategy API lives in `Core`, so that a custom Strategy needs only `Core`:

```csharp
public interface IAnalysisStrategy
{
    string Name { get; }                       // e.g. "record"
    string TraceMode { get; }                  // run.json traceMode, e.g. "naive"
    void Validate(StrategyOptions options);    // throws StrategyException -> INVALID_STRATEGY
    StrategyResult Run(AnalysisContext context, CancellationToken cancellation);
}

public sealed record AnalysisContext(
    TargetApplication Application,             // assembly path, arguments (memory only), source
    IReadOnlyList<TargetMethod> Targets,       // TargetId = position in --method order
    TimeSpan Timeout,
    ValueLimits Limits,
    string WorkDirectory,                      // <Session directory>/.dotreplay
    IInstrumentation Instrumentation);

public sealed record StrategyResult(
    IReadOnlyList<RecordedCall> Calls,         // in any order; each has a global Sequence
    IReadOnlyList<RecordedThread> Threads,
    IReadOnlyList<Finding> Findings,           // empty for record
    RunEnd End);

public abstract record RunEnd
{
    public sealed record Completed(int ExitCode) : RunEnd;
    public sealed record TimedOut(TimeSpan After) : RunEnd;
    public sealed record Crashed(string Reason) : RunEnd;
}
```

A Strategy returns the calls collected so far together with `TimedOut` or `Crashed`. It does not push calls to a sink while the Target application runs: the Recorder already keeps them in files, so the result is read once, when the process has ended.

`IInstrumentation` is defined in `Core` and implemented in `Instrumentation`:

```csharp
public interface IInstrumentation
{
    ResolvedTargets Resolve(TargetApplication application,
                            IReadOnlyList<MethodSignature> methods, IReadOnlyList<string> fields);
    InstrumentedApplication Instrument(TargetApplication application,
                                       IReadOnlyList<TargetMethod> targets, string directory);
    TargetRun Run(ProcessLaunch launch, TimeSpan timeout, CancellationToken cancellation);
    Recording Read(string recordingDirectory);
}
```

The stage itself:

```csharp
public sealed class AnalysisStage(
    IInstrumentation instrumentation, StrategyLoader strategies,
    SessionDirectory session, TimeProvider clock)
{
    public AnalysisPlan Validate(AnalysisRequest request);   // throws StageError
    public StageReport Run(AnalysisPlan plan, CancellationToken cancellation);
}
```

`AnalysisPlan` can only be created by `Validate`, so `Run` never sees an input that was not validated. Other `Core` types: `StageError(ErrorCode, message)`, `StageReport(StageStatus, ErrorCode?, message?)`, `ValueLimits(MaxDepth, MaxElements, MaxStringLength)`, and `MethodSignature`. `MethodSignature` is a value object that parses `Ns.Type.Method(int,string)` and resolves C# aliases, as `MethodSpec` and `TypeNames` did in the Mono.Cecil experiment.

#### Class design

```mermaid
classDiagram
  class IAnalysisStrategy {
    <<interface>>
    +Name string
    +TraceMode string
    +Validate(options)
    +Run(context, cancellation) StrategyResult
  }
  class IInstrumentation {
    <<interface>>
    +Resolve(application, methods, fields) ResolvedTargets
    +Instrument(application, targets, directory) InstrumentedApplication
    +Run(launch, timeout, cancellation) TargetRun
    +Read(directory) Recording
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
    +Build(targets, result)$ TraceFile
  }
  class RunSummaryBuilder {
    +Build(targets, trace, mode, report, createdAt)$ RunFile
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
| `AnalysisStage` | Analysis | Validates the request in the order of the use case, runs the Strategy, maps `RunEnd` to the stage status, and writes `trace.json` and `run.json`. |
| `StrategyLoader` | Analysis | Returns a validated Strategy. Built-in catalog: `record`. `sharpdetect`, `interleaving` and `fuzzing` are named for O1; until they exist, selecting them gives `INVALID_STRATEGY` ("not available"). A custom Strategy is loaded in its own `AssemblyLoadContext` with an `AssemblyDependencyResolver`, which shares `Core` with the host, so that `IAnalysisStrategy` is the same type on both sides. `INVALID_STRATEGY` when the file is missing, the load fails, the assembly does not hold exactly one matching implementation, or `Validate` throws. No default Strategy is loaded instead (flow 4.a). |
| `RecordStrategy` | Analysis | The default Strategy: instrument once, run once, read the recording. `TraceMode` is `naive`. |
| `TraceBuilder` | Analysis | Pure. Sorts the calls by `Sequence` and numbers them as `callIndex`. Numbers the threads in the order of their first call. Adds the declared type to a top-level `null`. Writes `skipped` for a `captureId` that has no value. Translates the references in findings to `callIndex` and `threadId`. |
| `RunSummaryBuilder` | Analysis | Pure. Builds `run.json`: `targets[]`, `typeNames`, `traceMode`, `recorded`, `counts.calls`, `status` and `error`. |
| `InstrumentationService` | Instrumentation | Implements `IInstrumentation` from the classes below. |
| `AssemblyInspector` | Instrumentation | Reads the assembly with Mono.Cecil, resolves every Target method and field, and reports **all** missing ones at once (flow 3.a). It keeps each method's metadata token, so that Mono.Cecil types never reach `Core`. |
| `Weaver` | Instrumentation | Per Target method: `Enter(targetId, values)` at the start. The body is wrapped in a `try`/`catch` that calls `Threw(sequence, values, exception)` and rethrows. Every `ret` leaves to one exit block that calls `Exit(sequence, values)`. The values are the arguments, then the bound fields. It writes new symbols, so that the `.pdb` matches the rewritten assembly. |
| `ApplicationDeployer` | Instrumentation | Copies the Target application to `.dotreplay/instrumented/`, replaces the woven assembly, and loads the Recorder through `DOTNET_STARTUP_HOOKS`, so that `deps.json` stays unchanged also for applications with NuGet dependencies. |
| `TargetProcessRunner` | Instrumentation | Starts `dotnet <assembly>` with an argument list (no shell), waits up to the timeout, and kills the whole process tree when it fires. |
| `RecordingReader` | Instrumentation | Merges the per-thread recording files into one `Recording`, and drops a last line that was cut off by a kill. |

#### Recorder runtime

`DotReplay.Recorder.dll` runs inside the Target application, so it depends only on the .NET base class library, never on `Core` or a NuGet package whose version could clash with the Target application's.

| Class | Responsibility |
| --- | --- |
| `StartupHook` | Loaded by `DOTNET_STARTUP_HOOKS` before `Main`. Reads its configuration from `DOTREPLAY_*` environment variables (recording folder, value limits; never secrets) and installs the process markers. Because it is already loaded, the woven references to the Recorder resolve without `deps.json`. |
| `CallRecorder` | The methods the woven code calls: `Enter`, `Exit` and `Threw`. Each serializes its snapshot at once, so later changes to an object do not change it. |
| `ThreadLog` | One append-only JSON Lines file per thread (`[ThreadStatic]` writer), flushed after every event. The global start order comes from `Interlocked.Increment` on a sequence number. No shared lock is taken, so the Recorder adds no ordering between threads (see the sharpdetect Strategy). |
| `ValueSerializer` | Turns .NET values into contract values by reflection, as in the Mono.Cecil experiment. It applies `ValueLimits`: a value beyond them is written as `truncated` (`TRUNCATED`). A value it cannot serialize is written as `skipped` (`UNSUPPORTED`). |
| `ProcessMarkers` | Writes a `processExit` event on `AppDomain.ProcessExit`, and an `unhandled` event with the exception type and message on `AppDomain.UnhandledException`. |

Recording events: `thread` (managed thread id and name, at a thread's first call), `enter`, `exit`, `threw`, `processExit` and `unhandled`. The recording is written while the Target application runs, so a crash or a kill keeps everything up to the last flushed event.

The run end is decided from the process and the markers:

- **`TimedOut`:** the timeout fired, and the process tree was killed (`TIMEOUT`).
- **`Crashed`:** there is an `unhandled` event, or there is no `processExit` event, e.g. a fatal runtime error or a kill from outside (`TARGET_CRASHED`).
- **`Completed`:** otherwise, whatever the exit code. Many applications exit with a non-zero code on purpose. The exit code is printed to the standard output.

#### Output

`run.json`:

- `targets[i].targetId` is `i`, in the order of `--method`. `captured` lists the arguments, then the bound fields. An argument without a name in the metadata is named `arg<position>`, and two fields with the same name are written `Type.field`.
- `traceMode` is the Strategy's `TraceMode`, and `recorded` is `{ "exit": true, "outcome": true }`.
- `status` is `ok` when the output is `COMPLETE`. It is `failed`, with `error` set to `"<CODE>: <message>"`, when the stage ended with an error, also when it is `PARTIAL`.

`trace.json`:

- Every call has `target`. A call that threw has an `exit` snapshot and `outcome: threw`. A call that did not finish has `exit: null` and no `outcome`.
- `threads[]` is always written by `record`: `nativeId` is the managed thread id as text, and `name` is the thread's name at its first call. So every call has `thread`.
- `findings` (O1, concurrency Strategies only): a list of findings of kind `deadlock` or `dataRace`, as designed in the SharpDetect experiment. They refer to `threadId` and `callIndex`, and carry a `detector` label. The key is a DotReplay addition, which contract v1 allows. If the contract later adds its own `findings` key, DotReplay has to follow it.

Backend-private files in the Session directory:

- `.dotreplay/target.json`: the assembly path and the source folder, which the later stages need. The application arguments are not stored (R18).
- `.dotreplay/instrumented/` and `.dotreplay/recording/`: working folders, removed at the end of the stage.

`trace.json` is written before `run.json`, each atomically (temporary file, then rename), and the controller writes the Manifest last (R28).

#### Failures

This section describes, who throws which exceptions and faults from `doc/errorrs.md`.

| Code | Raised by | Manifest | `run.json` | `trace.json` | Exit code |
| --- | --- | --- | --- | --- | --- |
| `INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS` | `Cli` | not written | not written | not written | 1 |
| `MISSING_TARGET_APPLICATION` | `AnalysisStage` | `FAILED` | `failed` | not written | 1 |
| `MISSING_TARGET_METHODS` | `AssemblyInspector` | `FAILED` | `failed` | not written | 1 |
| `INVALID_STRATEGY` | `StrategyLoader` | `FAILED` | `failed` | not written | 1 |
| `TIMEOUT` | `TargetProcessRunner` → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| `TARGET_CRASHED` | `RecordingReader` markers → `AnalysisStage` | `PARTIAL` | `failed` | calls so far | 0 |
| value markers `UNSUPPORTED`, `TRUNCATED` | `ValueSerializer` | `COMPLETE` | `ok` | written | 0 |

Configuration errors write nothing, because the Session directory may not be known yet. The exit code is non-zero only for `FAILED`, as in the postconditions of [pipeline_run.md](use-cases/pipeline_run.md); for `PARTIAL` the error code and message are still printed to the standard error output. Every error is printed as `Error: <CODE>: <message>`.

#### Limitations and open points

- **Not yet handled by the weaver:** `async` methods and iterators (only the first part of the state machine would be recorded), generic methods and types, and `ref`/`out` parameters. They are part of the milestone "Analysis of .NET-specific constructs; list of unsupported ones".
- **Startup hook:** loading the Recorder through `DOTNET_STARTUP_HOOKS` is to be verified in M2. The fallback is to add the Recorder to the copied `deps.json`.
- **`Interlocked` and SharpDetect:** whether SharpDetect treats the Recorder's `Interlocked.Increment` as synchronization is to be verified in O1.
- **Start-up time (R15):** the Target application is woven again on every run. Caching the instrumented copy is left to O2.