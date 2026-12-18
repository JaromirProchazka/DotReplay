# Analysis - Value collection of Target methods

- **Requirements covered:** R1, R2, R3, R7, R10, R12 (in part), R13, R16, R17, R18, R21, R23, R24, R25, R26, R27, R28, R29, R33
- **Preconditions:**
  1. The User has a CLI Target application.
  2. The User has CLI arguments as configuration for the Target application.
  3. The User has Target methods relevant to the bug (they might be generated from logs).
  4. The System is installed with all its dependencies.
  5. A configured analysis Strategy is accessible to the System (if none is provided, the default is the `record` Strategy).

## Basic Flow

1. User runs the System, giving the path to the Target application, the application CLI arguments, a list of Target methods, the Session directory and optionally the Strategy as CLI arguments.
2. System validates that the Target application exists.
3. System validates that the Target methods are present in the Target application.
4. System loads the Strategy and validates it.
5. System runs the Target application with the Strategy, which uses the System's instrumentation, to collect the Argument values of the specified Target methods until the Target application exits.
6. System produces an Analysis output file with the captured Argument values.

## Alternative Flows

- 1.a. User runs the System, giving the inputs of step 1 in a JSON Run configuration. System validates the file and continues with step 2.
  - 1.a.a. The file is not valid JSON, is not a JSON object or has an unknown key or a value of the wrong JSON type, or a required option is given neither in it nor on the command line; System terminates with the `INVALID_JSON` or `MISSING_REQUIRED_FIELDS` error and an error message. No Manifest is written.
- 1.b. The options or the Run configuration are invalid (an unknown option, a missing value, a missing required option when no Run configuration is given, a value of the wrong form on the command line or in the file, a Run configuration that does not exist or cannot be read, or a Session directory that is the Target application's folder or lies inside it); System terminates with the `INVALID_ARGUMENTS` error and an error message. No Manifest is written.
- 2.a. The Target application does not exist, cannot be read or is not a .NET assembly; System terminates with the `MISSING_TARGET_APPLICATION` error and an error message.
- 3.a. Some Target methods or fields are missing, a Target method cannot be targeted or its signature matches several methods, or a field cannot be read by any Target method; System terminates with the `MISSING_TARGET_METHODS` error and an error message listing all of them.
- 4.a. The Strategy is invalid; System terminates with the `INVALID_STRATEGY` error and an error message, and does not load a default Strategy.
- 5.a. A value, such as an unsupported object, cannot be captured; System marks it in the Analysis output file as `UNSUPPORTED`. A value that exceeds a configured limit is marked as `TRUNCATED`, except an array or collection over its size limit, which keeps its first elements and its real length. The output stays `COMPLETE`.
- 5.b. The Target application hangs (e.g. a deadlock); after the configurable timeout, System stops it and ends the stage with the `TIMEOUT` error and an error message. The Analysis output file keeps the values captured so far, even if there are none, `run.json` has status `failed` with the error, and the Manifest records the output as `PARTIAL`.
- 5.c. The Target application ends abnormally (an unhandled exception, a fatal runtime error or a kill from outside; a non-zero exit code alone is not a crash); System ends the stage with the `TARGET_CRASHED` error and an error message, and does not crash itself. The Analysis output file keeps the values captured so far, even if there are none, `run.json` has status `failed` with the error, and the Manifest records the output as `PARTIAL`.
- 5.d. The Target application cannot be instrumented or run (weaving or copying it fails, its process cannot start, its recording cannot be read, or the Recorder does not load in it); System terminates with the `INSTRUMENTATION_FAILED` error and an error message. `run.json` has status `failed` with the error.
- 5.e. The Strategy fails while it runs; System terminates with the `STRATEGY_FAILED` error and an error message. `run.json` has status `failed` with the error.
- 5.f. The number of recorded calls reaches the configurable `maxCalls` limit; System records no further calls and continues until the Target application exits. The Analysis output file holds the first `maxCalls` calls, `run.json` has status `ok`, and the Manifest records the output as `PARTIAL` with a message.
- \*.a. The User stops the System (e.g. Ctrl+C) at any step before the stage's final writes (see [Controller](../architecture.md#controller)); System stops the Target application, if it runs, and ends the stage with the `CANCELLED` error and an error message. The Analysis output file keeps the values captured so far, even if there are none, `run.json` has status `failed` with the error, and the Manifest records the output as `PARTIAL`. A validation of steps 2 to 4 that fails ends with its own error, even after a Ctrl+C.
- \*.b. The Session directory cannot be created, written or cleaned of the files of an earlier run; System terminates with the `SESSION_DIRECTORY_ERROR` error and an error message.
- \*.c. The System fails unexpectedly; System terminates with the `INTERNAL_ERROR` error and an error message.

## Postconditions

1. An Analysis output file with the captured Argument values, and `run.json` and `.dotreplay/target.json`.
2. The Session directory holds no output of an earlier run: an earlier run's Analysis output file, Test suite, test results and Manifest are removed (R33).
