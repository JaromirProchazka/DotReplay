# Test running

- **Requirements covered:** R5, R11, R20, R23, R26, R27, R28, R33
- **Preconditions:**
  1. A Test suite exists.
  2. The User has a List of selected tests (if none is provided, all tests are selected).

## Basic Flow

1. System validates that the Test suite exists and is valid.
2. System validates the List of selected tests.
3. System runs the selected tests from the Test suite.
4. System collects the test results and Traces.

## Alternative Flows

- 1.a. The Test suite does not exist; System terminates with the `MISSING_TEST_SUITE` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- 1.b. The command-line options are invalid (an unknown option, a missing value, a missing required option or a value of the wrong form); System terminates with the `INVALID_ARGUMENTS` error and an error message. If `--run-dir` names an existing directory, `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results, and the Manifest records the stage as `FAILED`, as the contract's `run-tests` requires; otherwise nothing is written.
- 1.c. The Test suite is invalid (`tests.json` is not valid); System terminates with the `INVALID_TEST_SUITE` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- 2.a. The List of selected tests is invalid; System terminates with the `INVALID_TEST_LIST` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- 3.a. Listing the tests of the build crashes or hangs; System runs no test and terminates with the `TEST_RUN_CRASHED` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- 3.b. A test runs for too long; System terminates the test, marks its result with the `TEST_TIMEOUT` fault (status `timeout` in `results.json`) and continues with the other tests. The Manifest records the output as `PARTIAL`.
- 3.c. The Test suite cannot be built (e.g. because the User changed a Target method's signature); System runs no test and terminates with the `TEST_BUILD_FAILED` error and an error message that gives the build errors. In `results.json`, if it can be written, each selected test gets an `error` result with the build errors, as the contract requires for tests that do not compile, and the other tests keep their results.
- 3.d. The build of the Test suite lacks a selected test (`tests.json` and the test project disagree); System runs no test and terminates with the `INVALID_TEST_SUITE` error and an error message listing the missing tests. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- 3.e. A test crashes its test host (e.g. by a `StackOverflowException` or `Environment.Exit` in the Target method); System marks its result with the `TEST_CRASHED` fault (status `error` in `results.json`) and continues with the other tests. The Manifest records the output as `PARTIAL`.
- \*.a. The User stops the System (e.g. Ctrl+C) at any step before the stage's final writes (see [Controller](../architecture.md#controller)); System stops the running tests and ends the stage with the `CANCELLED` error and an error message. The test results and Traces collected so far are kept, `results.json` gets a top-level `error`, and the Manifest records the output as `PARTIAL`.
- \*.b. The Session directory cannot be written, or a working folder left by an earlier run cannot be removed; System terminates with the `SESSION_DIRECTORY_ERROR` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.
- \*.c. The System fails unexpectedly; System terminates with the `INTERNAL_ERROR` error and an error message. `results.json`, if it can be written, gets a top-level `error` and keeps the earlier results.

## Postconditions

1. Serialized test results and Traces.
2. The results of the selected tests that ran, or that did not build (3.c), replace their earlier results; the results of the other tests are kept (R33).
3. A test running that does not fail as a whole, i.e. that ends without an error or with `TEST_BUILD_FAILED`, removes the top-level `error` of `results.json`. `run.json` is never changed.
4. `run-tests` ends with exit code `0` exactly when the selected tests were executed, whatever their results, also with `TEST_TIMEOUT` and `TEST_CRASHED` faults, and with a non-zero exit code after any error, as the contract's `run-tests` requires. For the full run, see [pipeline_run.md](pipeline_run.md) postcondition 2.
