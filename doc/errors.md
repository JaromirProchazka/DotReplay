# Errors and Faults

This file documents every error, fault and value marker defined in the documentation, split by stage (R26):

- **Errors** end the stage with the error code and an error message on the standard error output.
  - Configuration errors (`INVALID_ARGUMENTS`, `INVALID_JSON`, `MISSING_REQUIRED_FIELDS`) are found before any stage starts, so the System writes and removes nothing in the Session directory, not even the Manifest.
  - Any other error that ends the stage without output is recorded in the Manifest as `FAILED`.
  - An error that ends the stage while it collects output (a crash, a timeout or a cancellation) keeps the output collected so far, even if it is empty, and the Manifest records it as `PARTIAL`.
- **Faults** affect a single test. The stage reports the fault and continues with the other tests, and the Manifest records the output as `PARTIAL`.
- **Value markers** mark a single value in the analysis output file. The stage continues, and the output stays `COMPLETE`.

The exit code of the System is `1` after a configuration error or a `FAILED` stage, `130` after `CANCELLED`, and `0` otherwise, also when a stage ended as `PARTIAL`.

Errors and faults tell the User that something in their configuration or Target application needs attention; only `INTERNAL_ERROR` reports a defect of the System. Value markers report a limitation of the System, not a mistake of the User.

## Errors

### All stages

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `CANCELLED` | The User stopped the System (e.g. Ctrl+C). The stage stops the processes it started and keeps the output collected so far, even if it is empty. In the full run, the next stages do not run. | `PARTIAL` | [analysis.md](use-cases/analysis.md) \*.a, [test_generation.md](use-cases/test_generation.md) \*.a, [tests_run.md](use-cases/tests_run.md) \*.a, [pipeline_run.md](use-cases/pipeline_run.md) \*.a |
| `SESSION_DIRECTORY_ERROR` | The Session directory cannot be created, written, or cleaned of the files of an earlier run (R33). | `FAILED`, if the Manifest can be written | [analysis.md](use-cases/analysis.md) \*.b, [test_generation.md](use-cases/test_generation.md) \*.b, [tests_run.md](use-cases/tests_run.md) \*.b |
| `INTERNAL_ERROR` | An unexpected failure of the System itself. | `FAILED` | [analysis.md](use-cases/analysis.md) \*.c, [test_generation.md](use-cases/test_generation.md) \*.c, [tests_run.md](use-cases/tests_run.md) \*.c |

### Analysis

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `INVALID_ARGUMENTS` | The command-line options are invalid: an unknown option, a missing value or a value of the wrong form. | not written | [analysis.md](use-cases/analysis.md) 1.b, [pipeline_run.md](use-cases/pipeline_run.md) 1.b |
| `INVALID_JSON` | The Run configuration file is not valid JSON. | not written | [analysis.md](use-cases/analysis.md) 1.a.a |
| `MISSING_REQUIRED_FIELDS` | The Run configuration file lacks required fields. | not written | [analysis.md](use-cases/analysis.md) 1.a.a, R17 |
| `MISSING_TARGET_APPLICATION` | The Target application does not exist or is not a .NET assembly. | `FAILED` | [analysis.md](use-cases/analysis.md) 2.a, R17 |
| `MISSING_TARGET_METHODS` | Some Target methods or fields are not present in the Target application, or a field cannot be read by any Target method. The message lists all of them. | `FAILED` | [analysis.md](use-cases/analysis.md) 3.a, R16 |
| `INVALID_STRATEGY` | The selected Strategy cannot be loaded or is invalid. | `FAILED` | [analysis.md](use-cases/analysis.md) 4.a, R25 |
| `INSTRUMENTATION_FAILED` | The Target application cannot be instrumented: weaving or copying it failed, or the recorder did not load in the Target application. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.d |
| `STRATEGY_FAILED` | The Strategy failed while it was running, other than by an instrumentation failure. `run.json` has status `failed` with the error. | `FAILED` | [analysis.md](use-cases/analysis.md) 5.e, R24 |
| `TIMEOUT` | The Target application ran longer than the configured timeout (e.g. a deadlock). The values captured so far are kept, and `run.json` has status `failed` with the error. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.b, R27 |
| `TARGET_CRASHED` | The Target application ended abnormally: an unhandled exception, a fatal runtime error or a kill from outside. A non-zero exit code alone is not a crash. The values captured so far are kept, `run.json` has status `failed` with the error, and the System itself does not crash. | `PARTIAL` | [analysis.md](use-cases/analysis.md) 5.c |

### Test generation

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_ANALYSIS_OUTPUT` | The analysis output file does not exist. | `FAILED` | [test_generation.md](use-cases/test_generation.md) 1.a |
| `INVALID_ANALYSIS_OUTPUT` | The analysis output file is invalid. | `FAILED` | [test_generation.md](use-cases/test_generation.md) 1.b |

### Test running

| Code | Meaning | Manifest status | Source |
| --- | --- | --- | --- |
| `MISSING_TEST_SUITE` | The Test suite does not exist. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 1.a |
| `INVALID_TEST_LIST` | The List of selected tests is invalid. | `FAILED` | [tests_run.md](use-cases/tests_run.md) 2.a, R20 |
| `TEST_RUN_CRASHED` | The test running crashed. The test results and Traces collected so far are kept, and the System terminates gracefully. | `PARTIAL` | [tests_run.md](use-cases/tests_run.md) 3.a, R26 |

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
