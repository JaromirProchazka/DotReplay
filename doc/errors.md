# Errors and Faults

This file documents every error, fault and value marker defined in the documentation, split by stage, and those of the `describe-target` command (R26):

- **Errors** end the stage with the error code and an error message on the standard error output.
  - Configuration errors (`INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS`) are found before any stage starts, so the System writes and removes nothing in the Session directory, not even the Manifest. The one exception is `INVALID_ARGUMENTS` of `run-tests`, which the contract requires to be written to `results.json`, and which the Manifest then records as `FAILED` (see [Test running](#test-running)).
  - Any other error that ends the stage without output is recorded in the Manifest as `FAILED`. Where the contract requires, the stage still writes the failure itself, e.g. `run.json` with status `failed`, or an `error` result for each test that did not build (`TEST_BUILD_FAILED`).
  - A Manifest that cannot be written, or cleaned before a stage, is only a warning, not `SESSION_DIRECTORY_ERROR`: the stage's output stands, and the exit code stays the stage's (see [Controller](architecture.md#controller)).
  - An error that ends the stage while it collects output (a crash or timeout of the Target application, or a cancellation) keeps the output collected so far, even if it is empty, and the Manifest records it as `PARTIAL`.
- **Faults** affect a single test. The stage reports the fault and continues with the other tests, and the Manifest records the output as `PARTIAL`.
- **Value markers** mark a single value in the Analysis output file. The stage continues, and the output stays `COMPLETE`.
- **Error documents** are the contract's error documents of the `describe-target` command, which say why no Target method can be recorded at a line. The command prints one as its answer, with exit code `1` (see [`describe-target`](#describe-target)).

The exit code of the System is `1` after a configuration error, an `INTERNAL_ERROR` before the request is built, or a `FAILED` stage, `130` after `CANCELLED`, and `0` otherwise, also when a stage ended as `PARTIAL`. In the full run, the last stage that ran decides, so a cancelled analysis that the full run goes on from does not end with `130`. Under the `record` command, a test running that ends with neither `CANCELLED` nor `SESSION_DIRECTORY_ERROR` ends with `0`, because the contract reports the failures of test execution in `results.json` only (rule 8). The `describe-target` command ends with `0` after a Target description, `1` after the contract's error document, `130` after `CANCELLED`, and `2` after any other error, configuration errors included, because the contract reserves `1` for the error document.

Errors and faults tell the User that something in their configuration or Target application needs attention; only `INTERNAL_ERROR` reports a defect of the System. Value markers report a limitation of the System, not a mistake of the User.

## Errors

### All stages

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | The command or its options are invalid: an unknown command or option, a missing value, a missing required option when neither `--config` nor a Record request is given, a value of the wrong form on the command line or in the Run configuration, an unknown test generator, or a Session directory that is the Target application's folder or lies inside it; or the Run configuration given by `--config` does not exist or cannot be read. For the `record` command, also: its Record request does not exist or cannot be read, its `language` is not `dotnet`, its `baseDir` is not an absolute path, a `capture` key is neither `arg:<position>` nor `field:<full name>`, or its Session directory cannot be read, or holds files other than `manifest.json` but neither `run.json` nor `request.json`. For `describe-target`, also: a missing `--file` or `--line`, a `--line` that is not a positive integer, `--config` without `--configuration` or the reverse, a `--file` or `--config` file that does not exist or cannot be read, or a front end's recording configuration file without a configuration of the given name, or whose configuration's `language` is not `dotnet`. | not written; for `run-tests` whose `--run-dir` names an existing directory, `FAILED` | [analysis.md](use-cases/analysis.md) 1.b, [pipeline_run.md](use-cases/pipeline_run.md) 1.b, 1.c.a, [test_generation.md](use-cases/test_generation.md) 1.c, [tests_run.md](use-cases/tests_run.md) 1.b, [target_description.md](use-cases/target_description.md) 1.a |
| `CANCELLED` | The User stopped the System (e.g. Ctrl+C). The stage stops the processes it started and keeps the output collected so far, even if it is empty. In the full run, the next stages do not run, except after a cancelled analysis: the full run goes on with its calls so far, and a second Ctrl+C stops it. `describe-target` prints nothing on the standard output. | `PARTIAL`; not written by `describe-target` | [analysis.md](use-cases/analysis.md) \*.a, [test_generation.md](use-cases/test_generation.md) \*.a, [tests_run.md](use-cases/tests_run.md) \*.a, [pipeline_run.md](use-cases/pipeline_run.md) 2.b, \*.a, [target_description.md](use-cases/target_description.md) \*.a |
| `SESSION_DIRECTORY_ERROR` | The Session directory cannot be created, written, or cleaned of the files of an earlier run (R33). | `FAILED`, if the Manifest can be written | [analysis.md](use-cases/analysis.md) \*.b, [test_generation.md](use-cases/test_generation.md) \*.b, [tests_run.md](use-cases/tests_run.md) \*.b, [pipeline_run.md](use-cases/pipeline_run.md) \*.b |
| `INTERNAL_ERROR` | An unexpected failure of the System itself. | `FAILED`, if the Session directory is known and exists, under `record` only after it passed its check; not written by `describe-target` | [analysis.md](use-cases/analysis.md) \*.c, [test_generation.md](use-cases/test_generation.md) \*.c, [tests_run.md](use-cases/tests_run.md) \*.c, [pipeline_run.md](use-cases/pipeline_run.md) \*.c, [target_description.md](use-cases/target_description.md) \*.c |

### Analysis

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `INVALID_JSON` | The Run configuration, or the Record request of the `record` command, is not valid JSON, is not a JSON object, or has an unknown key or a value of the wrong JSON type; or the Record request lacks a key that the contract requires, has no target, or has a `schemaVersion` other than 1. In a Record request, only the keys of its `dotnet` part are checked for unknown keys. For `describe-target`, also: the front end's recording configuration file is not valid JSON or not a JSON object, its `configurations` is not an array of objects, or the named configuration's `dotnet` part is not an object, or its `source` or `assembly` is not a string; other keys are not checked. | not written | [analysis.md](use-cases/analysis.md) 1.a.a, [pipeline_run.md](use-cases/pipeline_run.md) 1.a.a, 1.c.a, [target_description.md](use-cases/target_description.md) 1.b |
| `MISSING_REQUIRED_FIELDS` | A Run configuration or a Record request was given, and a required option is given neither in it nor on the command line. The message lists all of them. | not written | [analysis.md](use-cases/analysis.md) 1.a.a, [pipeline_run.md](use-cases/pipeline_run.md) 1.a.a, 1.c.a, R17 |
| `MISSING_TARGET_APPLICATION` | The Target application does not exist, cannot be read or is not a .NET assembly. | `FAILED` | [analysis.md](use-cases/analysis.md) 2.a, R17 |
| `MISSING_TARGET_METHODS` | Some Target methods or fields are not present in the Target application, a Target method cannot be targeted or its signature matches several methods, or a field cannot be read by any Target method. The message lists all of them. | `FAILED` | [analysis.md](use-cases/analysis.md) 3.a, R16 |
| `INVALID_STRATEGY` | The selected Strategy cannot be loaded or is invalid. | `FAILED` | [analysis.md](use-cases/analysis.md) 4.a, R25 |
| `INSTRUMENTATION_FAILED` | The Target application cannot be instrumented or run: weaving or copying it failed, its process could not start, its recording could not be read, or the Recorder did not load in it, e.g. because the .NET host failed before the Recorder loads (a library with no entry point, a missing runtime or a wrong platform). The message gives the cause: the text of the exception that caused the failure, or the exit code when the Recorder did not load. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.d |
| `STRATEGY_FAILED` | The Strategy failed while it was running, other than by an instrumentation failure. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.e, R24 |
| `TIMEOUT` | The Target application ran longer than the configured timeout (e.g. a deadlock). The values captured so far are kept, and `run.json` has status `failed` with the error. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.b, [pipeline_run.md](use-cases/pipeline_run.md) 2.b, R27 |
| `TARGET_CRASHED` | The Target application ended abnormally: an unhandled exception, a fatal runtime error or a kill from outside. A non-zero exit code alone is not a crash. The values captured so far are kept, `run.json` has status `failed` with the error, and the System itself does not crash. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.c, [pipeline_run.md](use-cases/pipeline_run.md) 2.b |

### Test generation

Every error of test generation except `INVALID_ARGUMENTS`, which writes nothing, sets the status of `run.json` to `failed` with the error, if `run.json` can be read and written: the contract's `status` covers test generation. This includes `CANCELLED`, `SESSION_DIRECTORY_ERROR` and `INTERNAL_ERROR`. Before that, the Test suite of an earlier run is removed together with `counts.tests` in `run.json` (R33), so `counts` always matches `tests.json`.

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_ANALYSIS_OUTPUT` | The Analysis output file, `run.json`, or the backend-private `.dotreplay/target.json` that the analysis stage writes with them, does not exist. | `FAILED`, if `--run-dir` exists | [test_generation.md](use-cases/test_generation.md) 1.a |
| `INVALID_ANALYSIS_OUTPUT` | The Analysis output file, `run.json` or `.dotreplay/target.json` is invalid, or the Target application named in `.dotreplay/target.json` or a Target method named in `run.json` no longer exists or its signature now matches several methods, or the Manifest records the analysis stage as `FAILED`. | `FAILED` | [test_generation.md](use-cases/test_generation.md) 1.b |

### Test running

This stage is the contract's `run-tests` command. Every error of test running except `TEST_BUILD_FAILED`, also `INVALID_ARGUMENTS`, `CANCELLED`, `SESSION_DIRECTORY_ERROR` and `INTERNAL_ERROR`, fails the test running as a whole: it is written as the top-level `error` of `results.json`, if `results.json` can be written, and the earlier results are kept; `CANCELLED` also keeps the fresh results so far. `INVALID_ARGUMENTS` is written only when `--run-dir` names an existing directory. `TEST_BUILD_FAILED` is written instead as an `error` result of each selected test, as the contract requires for tests that do not compile. The exit code of `run-tests` is `0` exactly when the selected tests were executed, whatever their results, also with `TEST_TIMEOUT` and `TEST_CRASHED` faults; after any error it is not `0`. The next test running that does not fail as a whole removes the top-level `error`. Test running never changes `run.json`.

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_TEST_SUITE` | The Test suite does not exist. | `FAILED`, if `--run-dir` exists | [tests_run.md](use-cases/tests_run.md) 1.a |
| `INVALID_TEST_SUITE` | `tests.json` is invalid: it is not valid JSON, its `schemaVersion` is not 1, it has no `tests` array, or a `testId` is missing, repeated or not of the form `<test class>#<test method>`; or the build of the test project lacks a selected test, i.e. `tests.json` and the test project disagree. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 1.c, 3.d |
| `INVALID_TEST_LIST` | The List of selected tests is invalid. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 2.a, R20 |
| `TEST_RUN_CRASHED` | Listing the tests of the build crashed or timed out, so no test was run. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 3.a, [pipeline_run.md](use-cases/pipeline_run.md) 4.c, R26 |
| `TEST_BUILD_FAILED` | The test project of the Test suite does not build (e.g. because the User changed a Target method's signature or the NuGet packages cannot be restored). No test is run; each selected test gets an `error` result that gives the build errors, and the other tests keep their results. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 3.c, [pipeline_run.md](use-cases/pipeline_run.md) 4.c, R26 |

### `describe-target`

When no Target method can be recorded at the line, the `describe-target` command prints the contract's error document, `{ "schemaVersion": 1, "error": { "kind": …, "message": "<CODE>: <message>" } }`, with exit code `1`. Its `kind` is the contract kind of the code. The command writes no Manifest and no file.

| Code | Contract kind | Meaning | Source |
| --- | --- | --- | --- |
| `NO_TARGET_METHOD` | `noTarget` | The line is not inside a method. | [target_description.md](use-cases/target_description.md) 2.a |
| `UNSUPPORTED_TARGET_METHOD` | `unsupported` | The method at the line cannot be targeted, e.g. a constructor, a property or one of its accessors, or a method whose parameter or return types are or contain a pointer or function pointer, or the line is in a lambda or anonymous method whose nearest enclosing member is a field or property initializer. The message says why. | [target_description.md](use-cases/target_description.md) 2.b, R16 |
| `UNRESOLVED_TYPE` | `unresolved` | A type of the method's signature, or of a value that can be captured, cannot be resolved from the source folder, the .NET 8 reference assemblies and, if the configuration gives `assembly`, the built Target application. The message names the type and says to build the Target application and set `assembly`, or to set `source`, and that types of the ASP.NET Core and Windows Desktop shared frameworks cannot be resolved. | [target_description.md](use-cases/target_description.md) 3.a, R16 |

## Faults

| Code | Stage | Meaning | Source |
| --- | --- | --- | --- |
| `TEST_COMPILE_ERROR` | Test generation | A generated test does not compile. The test is removed. | [test_generation.md](use-cases/test_generation.md) 3.a, [pipeline_run.md](use-cases/pipeline_run.md) 3.b |
| `TEST_TIMEOUT` | Test running | A test ran longer than the configured timeout. The test is terminated and its result is marked `TEST_TIMEOUT`: in `results.json` it has status `timeout` with the fault in its message. | [tests_run.md](use-cases/tests_run.md) 3.b, [pipeline_run.md](use-cases/pipeline_run.md) 4.b, R27 |
| `TEST_CRASHED` | Test running | A test ended its test host before it finished, e.g. by a `StackOverflowException` or `Environment.Exit` in the Target method. Its result has status `error` with the fault in its message, and the other tests still run. | [tests_run.md](use-cases/tests_run.md) 3.e, [pipeline_run.md](use-cases/pipeline_run.md) 4.a, R26 |

## Value markers

| Marker | Contract kind | Stage | Meaning | Source |
| --- | --- | --- | --- | --- |
| `UNSUPPORTED` | `skipped` | Analysis | The value cannot be captured, e.g. an unsupported object, a `ref` parameter or a `Span<T>`. | [analysis.md](use-cases/analysis.md) 5.a, R26 |
| `TRUNCATED` | `truncated` | Analysis | The value exceeds a configured limit: depth, string length or values per snapshot. An array or collection with more elements than its limit is not marked: it keeps its first elements and its real `length`, as the contract specifies. | [analysis.md](use-cases/analysis.md) 5.a, R29 |

In `trace.json`, a marked value is written as a value of the matching contract `kind`.
