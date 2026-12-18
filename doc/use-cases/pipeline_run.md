# Full Run

- **Requirements covered:** R6, R9, R17, R18, R20, R23, R25, R26, R28, R33
- **Preconditions:**
  1. The System is installed with all its dependencies.
  2. The User has a CLI Target application.
  3. The User has CLI arguments as configuration for the Target application.
  4. The User has Target methods relevant to the bug (they might be generated from logs).
  5. A configured analysis Strategy is accessible to the System (if none is provided, the default is the `record` Strategy).
  6. The System has the selected test generator (if none is selected, the default is the `exhaustive` generator: Exhaustive combinatorial testing).

## Basic Flow

1. User runs the System in the full run mode (`dotreplay [options]`), giving the path to the Target application, the application CLI arguments, a list of Target methods, the Session directory and optionally the Strategy, the test generator, `maxArgumentCombinations` and the test timeout as CLI arguments.
2. System runs the analysis stage as in [analysis.md](analysis.md), steps 2 to 6. It removes the outputs of an earlier run (R33), writes `run.json` and the Analysis output file to the Session directory and records the stage in the Manifest.
3. System runs the test generation stage as in [test_generation.md](test_generation.md). It writes the Test suite, adds the number of tests to `run.json` and records the stage in the Manifest.
4. System runs all tests of the Test suite as in [tests_run.md](tests_run.md). It writes the test results and records the stage in the Manifest.
5. System decides the User's next action from the test results and writes it as the next-step hint to the Manifest and to the standard output:
   - If the Test suite is empty, it tells the User that no Target method was called and to choose other Target methods.
   - If some tests failed, it lists the first 10 of them, with their number, and tells the User to inspect their Argument values, fix the bug and rerun them with `dotreplay run-tests --run-dir <dir> --test <testId>`.
   - If every test was skipped, it tells the User that no test ran and to read the skip reasons in the test code.
   - If at least one test passed and none failed, it tells the User to validate the bug fix, or to choose other Target methods and start a new full run if the bug was not reproduced.

## Alternative Flows

- 1.a. User gives the inputs of step 1 in a JSON Run configuration, as in [analysis.md](analysis.md) flow 1.a. System validates the file and continues with step 2.
  - 1.a.a. The file is invalid as in [analysis.md](analysis.md) flow 1.a.a; System terminates with the `INVALID_JSON` or `MISSING_REQUIRED_FIELDS` error and an error message. No Manifest is written.
- 1.b. The options or the Run configuration are invalid, as in [analysis.md](analysis.md) flow 1.b, the test generator is unknown, or the first argument is an unknown command; System terminates with the `INVALID_ARGUMENTS` error and an error message. No Manifest is written.
- 1.c. A front end runs the full run as the contract's `record` command (`dotreplay record --request <file> --run-dir <dir>`), giving the inputs of step 1 in a Record request and the Session directory. System validates the Record request as the contract requires, and its `dotnet` part as a Run configuration (1.a), and continues with step 2, where the analysis stage empties the Session directory and first writes `request.json`, the copy of the Record request. The Target application runs in the Record request's `baseDir`.
  - 1.c.a. The Record request does not exist or cannot be read, is not valid JSON or not a JSON object, lacks a key that the contract requires, has a value of the wrong JSON type, no target or a `schemaVersion` other than 1, its `language` is not `dotnet`, its `baseDir` is not an absolute path, a `capture` key is neither `arg:<position>` nor `field:<full name>`, or its `dotnet` part is missing or invalid as in 1.a.a or 1.b (only that part is checked for unknown keys); or the Session directory is the Target application's folder or lies inside it, cannot be read, or holds files other than `manifest.json` but neither `run.json` nor `request.json`; System terminates with the `INVALID_ARGUMENTS`, `INVALID_JSON` or `MISSING_REQUIRED_FIELDS` error and an error message, and changes nothing in the Session directory. No Manifest is written.
- 2.a. The analysis stage ends with an error and the Manifest records it as `FAILED`; `run.json` is still written, with status `failed` and the error, if it can be written and the error arose in the stage. System does not run the next stages. The next-step hint tells the User to fix the input named by the error code and start the full run again.
- 2.b. The analysis stage ends as `PARTIAL` because of `TIMEOUT`, `TARGET_CRASHED` or `CANCELLED` (the User stopped the System, e.g. with Ctrl+C to end a long-running Target application), and `run.json` gets status `failed` and the error, or because the `maxCalls` limit was reached, and `run.json` keeps status `ok`; System continues with step 3 using the values captured so far. A call that did not finish has an `exit` of `null` and no `outcome`. The next-step hint says that the Test suite is based on incomplete values.
- 3.a. The test generation stage ends with an error and the Manifest records it as `FAILED`; `run.json`, if it can be read, gets status `failed` and the error. System does not run the tests. The next-step hint tells the User to fix the input named by the error code and start the full run again.
- 3.b. The test generation stage ends as `PARTIAL` (the `maxArgumentCombinations` limit was reached, or a `TEST_COMPILE_ERROR` fault removed a test); System continues with step 4 using the tests that were generated.
- 4.a. A test crashes (the `TEST_CRASHED` fault); its result has status `error`, System runs the other tests, and the Manifest records the output as `PARTIAL`. System continues with step 5 and counts the test among those to inspect.
- 4.b. A test reports the `TEST_TIMEOUT` fault; its result has status `timeout` with the fault in its message, and the Manifest records the output as `PARTIAL`. System continues with step 5 and counts the test among those to inspect.
- 4.c. The test running stage ends with an error and the Manifest records it as `FAILED` (e.g. `TEST_BUILD_FAILED` or `TEST_RUN_CRASHED`); `results.json`, if it can be written, gets an `error` result for each selected test after `TEST_BUILD_FAILED`, and a top-level `error` otherwise, and `run.json` does not change. System does not decide the next action from the test results as in step 5. The next-step hint tells the User to fix the problem named by the error code and run `dotreplay run-tests --run-dir <dir>` again, or to start a new full run if a Target method changed.
- \*.a. The User stops the System (e.g. Ctrl+C) during test generation or test running, during the final writes of the analysis, or a second time after stopping the analysis (2.b); the stage that runs, or the next one, ends with the `CANCELLED` error as in its use case, keeps the output collected so far and the Manifest records it as `PARTIAL`. System does not run the next stages. The next-step hint tells the User that the run was cancelled and to start the full run again. A Ctrl+C during the final writes of test running has no effect (see [Controller](../architecture.md#controller)).
- \*.b. The Session directory cannot be created, written or cleaned of the files of an earlier run; the stage ends with the `SESSION_DIRECTORY_ERROR` error as in its use case, and the Manifest, if it can be written, records it as `FAILED`. System goes on as in 2.a, 3.a or 4.c.
- \*.c. The System fails unexpectedly; the stage ends with the `INTERNAL_ERROR` error as in its use case, and the Manifest, if the Session directory is known and exists, records it as `FAILED`; under the `record` command, only after the Session directory passed the check of 1.c.a, and before that the failure is only printed. System goes on as in 2.a, 3.a or 4.c. A failure while the System reads its options or makes the next-step hint writes no hint; the Manifest keeps the entries of the stages that ran.

## Postconditions

1. A Session directory, which follow the Back-end API, and a Manifest with the status of each stage that ran and the next-step hint. No output of an earlier run remains in it (R33).
2. The System ends with the exit code of the last stage that ran: `130` if it was cancelled (`CANCELLED`), `1` if it ended as `FAILED`, and `0` otherwise. Under the `record` command, a test running ends with `0` whatever its status, except after `CANCELLED` or `SESSION_DIRECTORY_ERROR`, because the contract reports the failures of test execution in `results.json` only. An invalid configuration, or an `INTERNAL_ERROR` before any stage ran, ends with `1`; an invalid configuration writes no Manifest.
