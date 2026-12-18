# Target description - Choosing Target methods in the source

- **Requirements covered:** R1, R9, R16, R26
- **Preconditions:**
  1. A front end, e.g. the Auto Debugger extension, lets the User choose Target methods in the source editor, and runs the System's `describe-target` command for them.
  2. The User has the C# source of the Target application, a .NET 8 application. It need not be built yet.
  3. The System is installed with all its dependencies.

## Basic Flow

1. The front end runs the System's `describe-target` command, giving the absolute path of a C# source file and a line in it, and optionally its recording configuration file with the name of a configuration in it, and its workspace folder.
2. System finds the method around the line: the innermost method whose declaration or body holds the line. Lambdas, anonymous methods and local functions cannot be targeted, so a line in one of them selects the method around it.
3. System resolves the method's signature and the types of its arguments and fields from the source of the Target application's project, from .NET 8 and, if the configuration gives `assembly`, from the built Target application.
4. System selects the values that can be captured: the method's arguments, then the fields of its class and of its base classes that the `record` command can bind to this method.
5. If no configuration was given, or its `dotnet` part is missing or lacks `source` or `assembly`, and the front end's workspace folder is known, System proposes the missing keys: the folder of the project, and a built Target application in the front end's workspace folder that holds the method.
6. System prints the Target description to the standard output: the signature, a short name, the line of the method's first modifier or, without one, of its return type, the values that can be captured, and the proposal, if any.

## Alternative Flows

- 1.a. The options are invalid (an unknown option, a missing `--file` or `--line`, a `--line` that is not a positive integer, `--config` without `--configuration` or the reverse), the source file or the recording configuration file does not exist or cannot be read, or the recording configuration file has no configuration of the given name, or one whose `language` is not `dotnet`; System terminates with the `INVALID_ARGUMENTS` error and an error message.
- 1.b. The recording configuration file is not valid JSON or not a JSON object, its `configurations` is not an array of objects, or the configuration's `dotnet` part is not an object, or its `source` or `assembly` is not a string; System terminates with the `INVALID_JSON` error and an error message.
- 2.a. The line is not inside a method; System prints the contract's error document with the `NO_TARGET_METHOD` error, whose message tells the User to put the cursor inside a method.
- 2.b. The method around the line cannot be targeted (a constructor, a property, indexer or event or one of their accessors, an operator, a finalizer, a method without a body, an explicit interface implementation, a method of a `file`-local type, top-level statements, or a method whose parameter or return types are or contain a pointer or function pointer), or the line is in a lambda or anonymous method whose nearest enclosing member is a field or property initializer; System prints the contract's error document with the `UNSUPPORTED_TARGET_METHOD` error, whose message says why.
- 3.a. A type of the signature, or of a value that could be captured, cannot be resolved; System prints the contract's error document with the `UNRESOLVED_TYPE` error, whose message names the type and tells the User to build the Target application and set `assembly` in the configuration, or to set `source`, and that types of the ASP.NET Core and Windows Desktop shared frameworks cannot be resolved.
- 5.a. No built Target application in the front end's workspace folder holds the method, e.g. before the first build; System proposes only the missing `source`, and a note tells the User to build the Target application, then set `assembly`.
- \*.a. The User stops the System (e.g. Ctrl+C); System terminates with the `CANCELLED` error and an error message.
- \*.c. The System fails unexpectedly; System terminates with the `INTERNAL_ERROR` error and an error message.

## Postconditions

1. The standard output holds exactly one JSON document, as the contract's `describe-target.schema.json` defines it: the Target description, with exit code `0`, or the contract's error document (2.a, 2.b, 3.a), with exit code `1`. After any other error it holds nothing, the error message is on the standard error output, and the exit code is `2`, or `130` after `CANCELLED`.
2. The System wrote no file and did not run the Target application.
3. The signature and the `captureKey`s are those that the `record` command accepts in a Record request ([pipeline_run.md](pipeline_run.md) 1.c).
