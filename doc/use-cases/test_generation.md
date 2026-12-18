# Test generation

- **Requirements covered:** R4, R10, R11, R12 (in part), R13, R22, R23, R26, R28, R30, R31, R33
- **Preconditions:**
  1. The analysis stage wrote the Analysis output file, `run.json` and `.dotreplay/target.json`.
  2. The System has the selected test generator (if none is selected, the default is the `exhaustive` generator: Exhaustive combinatorial testing).

## Basic Flow

1. System validates the Analysis output file, `run.json` and `.dotreplay/target.json`, and checks that the Target application and the Target methods they name still exist and that the Manifest does not record the analysis stage as `FAILED`. It accepts the `threads` of the Analysis output file and the `findings` that a concurrency Strategy adds (R30).
2. System incrementally generates the tests from the Argument values with the selected test generator, up to `maxArgumentCombinations` tests. It does not generate them all at once in memory, but continuously writes them through a pipeline to a temporary file, which replaces `tests.json` when the stage ends, also when it stops early, so that `tests.json` is always a complete JSON file (R22, R28).
3. System runs a per-test compile check, so that one bad test does not fail the whole run.

## Alternative Flows

- 1.a. The Analysis output file, `run.json` or `.dotreplay/target.json` does not exist; System terminates with the `MISSING_ANALYSIS_OUTPUT` error and an error message. `run.json`, if it can be read, gets status `failed` with the error.
- 1.b. The Analysis output file, `run.json` or `.dotreplay/target.json` exists but is invalid, the Target application or a Target method they name no longer exists, a Target method's signature now matches several methods, or the Manifest records the analysis stage as `FAILED`; System terminates with the `INVALID_ANALYSIS_OUTPUT` error and an error message. `run.json`, if it can be read, gets status `failed` with the error.
- 1.c. The command-line options are invalid (an unknown option, a missing value, a missing required option, a value of the wrong form or an unknown test generator); System terminates with the `INVALID_ARGUMENTS` error and an error message. Nothing in the Session directory is written or removed, not even the Manifest.
- 2.a. System reaches the `maxArgumentCombinations` limit; the output is still valid for test running, but the Manifest records it as `PARTIAL`.
- 2.b. The Analysis output file holds no calls; System generates an empty Test suite. The output stays `COMPLETE`.
- 3.a. A test does not compile; System reports the `TEST_COMPILE_ERROR` fault, removes the bad test and continues with the other tests. The Manifest records the output as `PARTIAL`.
- \*.a. The User stops the System (e.g. Ctrl+C) at any step before the stage's final writes (see [Controller](../architecture.md#controller)); System ends the stage with the `CANCELLED` error and an error message. The Test suite keeps the tests generated so far that passed the compile check, even if there are none, `run.json` has status `failed` with the error and their number in `counts.tests`, and the Manifest records the output as `PARTIAL`.
- \*.b. The Session directory cannot be written or cleaned of the files of an earlier run; System terminates with the `SESSION_DIRECTORY_ERROR` error and an error message. `run.json`, if it can still be read and written, gets status `failed` with the error.
- \*.c. The System fails unexpectedly; System terminates with the `INTERNAL_ERROR` error and an error message. `run.json`, if it can be read, gets status `failed` with the error.

## Postconditions

1. A (potentially large) Test suite. `counts.tests` in `run.json` is the number of tests in `tests.json`.
2. The Session directory holds no Test suite, test results or `counts.tests` of an earlier run (R33).
