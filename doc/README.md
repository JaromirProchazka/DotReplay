# DotReplay Documentation

This folder defines what DotReplay is and what it must do. It is the source of truth for intended behavior: if the code and the docs disagree, the docs win until the conflict is resolved.

## Where to start

Read these in order the first time:

1. [documentation.md](documentation.md), its chapters:
   - [Vision](documentation.md#vision): why the project exists and what it automates.
   - [Debugging workflow](documentation.md#debugging-workflow): the debugging loop DotReplay supports (analysis → test generation → test running → bug fix).
   - [List of Terms](documentation.md#list-of-terms): the domain terms. Use them exactly in code, names and messages.
2. [architecture.md](architecture.md): the modules, the controller, the stages and the Session directory.

## Reference

| File / Section | Use it when | Source-of-Truth Hierarchy |
| --- | --- | --- |
| [Requirements](documentation.md#requirements) | Implementing or changing a feature. Requirements have IDs (`R1`, `R2`, …); reference them in plans, commits and tests. | 1 (highest priority) |
| [use-cases/](use-cases/) | Implementing the behavior of a stage, the full run or the `describe-target` command. There is one use case per stage, [analysis](use-cases/analysis.md), [test generation](use-cases/test_generation.md) and [test running](use-cases/tests_run.md), one for the [full run](use-cases/pipeline_run.md), and one for the `describe-target` command, [target description](use-cases/target_description.md). | 2 |
| [Architectural Overview](architecture.md#overview) | Overall System design and architectural decisions. | 3 |
| [Specification](architecture.md#modules) |  Specification of Modules, their dependencies and how the controller calls the stages. | 4 |
| [errors.md](errors.md) | Reporting a failure. It lists every error, fault and value marker by stage, the error documents of `describe-target`, and how each affects the Manifest status. | 5 |
| [.limits.md](.limits.md) | Looking for the design decisions and known limitations of the specification, the requirements not yet covered, and the known inconsistencies of the docs and the demo. | - |
| [Evaluation](documentation.md#evaluation) | Planning benchmarks and the case study (R14, R15). | - |
| [Risks](documentation.md#risks) | Judging performance and technology limits. | - |
| [schedule/schedule.md](schedule/schedule.md) | Checking which milestone a feature belongs to. | - |

## Conventions

- **New use case:** copy [use-cases/.template.md](use-cases/.template.md).
- **New error code:** add it to the use case flow and to [errors.md](errors.md) in the same change.
- **New term:** add it to the [List of Terms](documentation.md#list-of-terms) before using it.
- **Inconsistencies:** if two documents disagree, raise it and resolve it in the docs before changing code.
