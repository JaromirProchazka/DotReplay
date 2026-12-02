# Test generation

- **Requirements covered:** R4, R22, R26, R31, R33
- **Preconditions:**
  1. An analysis output file exists.

## Basic Flow

1. System validates the analysis output file.
2. System incrementally generates the tests from the Argument values, up to `maxArgumentCombinations` tests. It does not generate them all at once in memory, but continuously writes them to the output tests file through a pipeline.
3. System runs a per-test compile check, so that one bad test does not fail the whole run.

## Alternative Flows

- 1.a. The analysis output file does not exist; System terminates with the `MISSING_ANALYSIS_OUTPUT` error and an error message.
- 1.b. The analysis output file is invalid; System terminates with the `INVALID_ANALYSIS_OUTPUT` error and an error message.
- 2.a. System reaches the `maxArgumentCombinations` limit; the output is still valid for test running, but the Manifest records it as `PARTIAL`.
- 2.b. The analysis output file holds no calls; System generates an empty Test suite. The output stays `COMPLETE`.
- 3.a. A test does not compile; System reports the `TEST_COMPILE_ERROR` fault, removes the bad test and continues with the other tests. The Manifest records the output as `PARTIAL`.
- \*.a. The User stops the System (e.g. Ctrl+C) at any step; System ends the stage with the `CANCELLED` error and an error message. The Test suite keeps the tests generated so far, even if there are none, `run.json` has status `failed` with the error, and the Manifest records the output as `PARTIAL`.
- \*.b. The Session directory cannot be written or cleaned of the files of an earlier run; System terminates with the `SESSION_DIRECTORY_ERROR` error and an error message.
- \*.c. The System fails unexpectedly; System terminates with the `INTERNAL_ERROR` error and an error message.

## Postconditions

1. A (potentially large) Test suite.
2. The Session directory holds no Test suite or test results of an earlier run (R33).
