# Errors and Faults

This file documents every error, fault and value marker defined in the documentation, split by stage (R26):

- **Errors** end the stage with the error code and an error message on the standard error output.
  - Configuration errors (`INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS`) are found before any stage starts, so the System writes and removes nothing in the Session directory, not even the Manifest. The one exception is `INVALID_ARGUMENTS` of `run-tests`, which the contract requires to be written to `results.json` (see [Test running](#test-running)).
  - Any other error that ends the stage without output is recorded in the Manifest as `FAILED`.
  - A Manifest that cannot be written, or cleaned before a stage, is only a warning, not `SESSION_DIRECTORY_ERROR`: the stage's output stands, and the exit code stays the stage's (see [Controller](architecture.md#controller)).
  - An error that ends the stage while it collects output (a crash, a timeout or a cancellation) keeps the output collected so far, even if it is empty, and the Manifest records it as `PARTIAL`.
- **Faults** affect a single test. The stage reports the fault and continues with the other tests, and the Manifest records the output as `PARTIAL`.
- **Value markers** mark a single value in the analysis output file. The stage continues, and the output stays `COMPLETE`.

The exit code of the System is `1` after a configuration error, a `FAILED` stage or `TEST_RUN_CRASHED`, `130` after `CANCELLED`, and `0` otherwise, also when a stage ended as `PARTIAL`. In the full run, the last stage that ran decides, so a cancelled analysis that the full run goes on from does not end with `130`.

Errors and faults tell the User that something in their configuration or Target application needs attention; only `INTERNAL_ERROR` reports a defect of the System. Value markers report a limitation of the System, not a mistake of the User.

## Errors

### All stages

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | The command or its options are invalid: an unknown command or option, a missing value, a missing required option when no Run configuration file is given, a value of the wrong form on the command line or in the Run configuration, an unknown test generator, or a Session directory that is the Target application's folder or lies inside it; or the Run configuration file given by `--config` does not exist or cannot be read. | not written; for `run-tests` whose `--run-dir` names an existing directory, `FAILED` | [analysis.md](use-cases/analysis.md) 1.b, [pipeline_run.md](use-cases/pipeline_run.md) 1.b, [test_generation.md](use-cases/test_generation.md) 1.c, [tests_run.md](use-cases/tests_run.md) 1.b |
| `CANCELLED` | The User stopped the System (e.g. Ctrl+C). The stage stops the processes it started and keeps the output collected so far, even if it is empty. In the full run, the next stages do not run, except after a cancelled analysis: the full run goes on with its calls so far, and a second Ctrl+C stops it. | `PARTIAL` | [analysis.md](use-cases/analysis.md) \*.a, [test_generation.md](use-cases/test_generation.md) \*.a, [tests_run.md](use-cases/tests_run.md) \*.a, [pipeline_run.md](use-cases/pipeline_run.md) 2.b, \*.a |
| `SESSION_DIRECTORY_ERROR` | The Session directory cannot be created, written, or cleaned of the files of an earlier run (R33). | `FAILED`, if the Manifest can be written | [analysis.md](use-cases/analysis.md) \*.b, [test_generation.md](use-cases/test_generation.md) \*.b, [tests_run.md](use-cases/tests_run.md) \*.b, [pipeline_run.md](use-cases/pipeline_run.md) \*.b |
| `INTERNAL_ERROR` | An unexpected failure of the System itself. | `FAILED` | [analysis.md](use-cases/analysis.md) \*.c, [test_generation.md](use-cases/test_generation.md) \*.c, [tests_run.md](use-cases/tests_run.md) \*.c, [pipeline_run.md](use-cases/pipeline_run.md) \*.c |

### Analysis

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `INVALID_JSON` | The Run configuration file is not valid JSON, is not a JSON object, or has an unknown key or a value of the wrong JSON type. | not written | [analysis.md](use-cases/analysis.md) 1.a.a, [pipeline_run.md](use-cases/pipeline_run.md) 1.a.a |
| `MISSING_REQUIRED_FIELDS` | A Run configuration file was given, and a required option is given neither in it nor on the command line. The message lists all of them. | not written | [analysis.md](use-cases/analysis.md) 1.a.a, [pipeline_run.md](use-cases/pipeline_run.md) 1.a.a, R17 |
| `MISSING_TARGET_APPLICATION` | The Target application does not exist, cannot be read or is not a .NET assembly. | `FAILED` | [analysis.md](use-cases/analysis.md) 2.a, R17 |
| `MISSING_TARGET_METHODS` | Some Target methods or fields are not present in the Target application, or a field cannot be read by any Target method. The message lists all of them. | `FAILED` | [analysis.md](use-cases/analysis.md) 3.a, R16 |
| `INVALID_STRATEGY` | The selected Strategy cannot be loaded or is invalid. | `FAILED` | [analysis.md](use-cases/analysis.md) 4.a, R25 |
| `INSTRUMENTATION_FAILED` | The Target application cannot be instrumented or run: weaving or copying it failed, its process could not start, its recording could not be read, or the recorder did not load in it, e.g. because the .NET host failed before the recorder loads (a library with no entry point, a missing runtime or a wrong platform). The message gives the cause: the text of the exception that caused the failure, or the exit code when the recorder did not load. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.d |
| `STRATEGY_FAILED` | The Strategy failed while it was running, other than by an instrumentation failure. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.e, R24 |
| `TIMEOUT` | The Target application ran longer than the configured timeout (e.g. a deadlock). The values captured so far are kept, and `run.json` has status `failed` with the error. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.b, R27 |
| `TARGET_CRASHED` | The Target application ended abnormally: an unhandled exception, a fatal runtime error or a kill from outside. A non-zero exit code alone is not a crash. The values captured so far are kept, `run.json` has status `failed` with the error, and the System itself does not crash. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.c |

### Test generation

Every error of test generation except `INVALID_ARGUMENTS`, which writes nothing, sets the status of `run.json` to `failed` with the error, if `run.json` can be read and written: the contract's `status` covers test generation. This includes `CANCELLED`, `SESSION_DIRECTORY_ERROR` and `INTERNAL_ERROR`. Before that, the Test suite of an earlier run is removed together with `counts.tests` in `run.json` (R33), so `counts` always matches `tests.json`.

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_ANALYSIS_OUTPUT` | The analysis output file, `run.json`, or the backend-private `.dotreplay/target.json` that the analysis stage writes with them, does not exist. | `FAILED` | [test_generation.md](use-cases/test_generation.md) 1.a |
| `INVALID_ANALYSIS_OUTPUT` | The analysis output file, `run.json` or `.dotreplay/target.json` is invalid, or the Target application named in `.dotreplay/target.json` or a Target method named in `run.json` no longer exists, or the Manifest records the analysis stage as `FAILED`. | `FAILED` | [test_generation.md](use-cases/test_generation.md) 1.b |

### Test running

This stage is the contract's `run-tests` command. Every error of test running, also `INVALID_ARGUMENTS`, `CANCELLED`, `SESSION_DIRECTORY_ERROR` and `INTERNAL_ERROR`, is written as the top-level `error` of `results.json`, if `results.json` can be written; the earlier results are kept. `INVALID_ARGUMENTS` is written only when `--run-dir` names an existing directory. The exit code is `0` exactly when the selected tests were executed, whatever their results, also with `TEST_TIMEOUT` faults; after any error it is not `0`. The next test running that ends without an error removes the top-level `error`. Test running never changes `run.json`.

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_TEST_SUITE` | The Test suite does not exist. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 1.a |
| `INVALID_TEST_SUITE` | `tests.json` is invalid: it is not valid JSON, its `schemaVersion` is not 1, it has no `tests` array, or a `testId` is missing, repeated or not of the form `<test class>#<test method>`. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 1.c |
| `INVALID_TEST_LIST` | The List of selected tests is invalid. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 2.a, R20 |
| `TEST_RUN_CRASHED` | The test running crashed. The test results and Traces collected so far are kept, `results.json` gets a top-level `error`, and the System terminates gracefully with exit code `1`, because not all selected tests were executed. | `PARTIAL` | [tests_run.md](use-cases/tests_run.md) 3.a, R26 |
| `TEST_BUILD_FAILED` | The test project of the Test suite does not build (e.g. because the User changed a Target method's signature or the NuGet packages cannot be restored), or its build lacks a selected test. No test is run, and the top-level `error` of `results.json` gives the build errors or the missing tests. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 3.c, [pipeline_run.md](use-cases/pipeline_run.md) 4.c, R26 |

## Faults

| Code | Stage | Meaning | Source |
| --- | --- | --- | --- |
| `TEST_COMPILE_ERROR` | Test generation | A generated test does not compile. The test is removed. | [test_generation.md](use-cases/test_generation.md) 3.a |
| `TEST_TIMEOUT` | Test running | A test ran longer than the configured timeout. The test is terminated and its result is marked `TEST_TIMEOUT`: in `results.json` it has status `timeout` with the fault in its message. | [tests_run.md](use-cases/tests_run.md) 3.b, [pipeline_run.md](use-cases/pipeline_run.md) 4.b, R27 |

## Value markers

| Marker | Contract kind | Stage | Meaning | Source |
| --- | --- | --- | --- | --- |
| `UNSUPPORTED` | `skipped` | Analysis | The value cannot be captured, e.g. an unsupported object, a `ref` parameter or a `Span<T>`. | [analysis.md](use-cases/analysis.md) 5.a, R26 |
| `TRUNCATED` | `truncated` | Analysis | The value exceeds a configured limit (depth, collection size, string length, values per snapshot). | R29 |

In `trace.json`, a marked value is written as a value of the matching contract `kind`.
