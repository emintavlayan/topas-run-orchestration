# The Copenhagen approach to medical physics software

## Railways for the core, bicycles for the edges

Our design philosophy takes inspiration from everyday transport in Copenhagen. A city can move many people along a predictable shared railway network, while bicycles provide the freedom to reach individual destinations. Both are useful; neither needs to do the other's job.

A software system can follow a similar pattern. Instead of asking every component to navigate its own route through shared mutable state, we build explicit tracks for the central workflows. Each operation accepts a defined input and returns a defined output. Results travel through small, composable functions, with expected failures routed explicitly rather than hidden.

At the boundaries, we need bicycles: practical, flexible ways to interact with the world. Eclipse, DICOM libraries, TOPAS, Slurm, files, databases and user interfaces have their own constraints. We embrace .NET interoperability, objects and imperative algorithms where they are useful, while keeping their effects visible and local.

The metaphor is an invitation, not a contest between programming paradigms. We use functional programming to manage complexity and choose other tools when they fit the problem better.

## Engineering principles

- **Domain first.** Model the language of medical physics and radiotherapy. Names should explain what a calculation or workflow means, not merely how it is implemented.
- **Types before orchestration.** Use meaningful records, discriminated unions, validated constructors and F# units of measure where appropriate. Distinguish missing, invalid, uncalibrated and validated data; do not silently turn one into another.
- **Functional core, imperative shell.** Prefer small pure functions and immutable domain values. Isolate external API calls, file operations, clocks, process execution and mutable state at clear boundaries. Local mutation for numerical performance is acceptable when contained and justified.
- **Railway-oriented programming.** Represent expected failure with `Result<'T, string>` and compose fallible workflows with FsToolkit.ErrorHandling computation expressions where practical. Errors must identify the failed operation and relevant context. Do not swallow failures or report success prematurely.
- **Explicit clinical decisions.** Prefer exhaustive `match value with` expressions, especially when enumerating clinical alternatives. Avoid wildcard branches that silently accept new clinical cases. Make assumptions, defaults, coordinate frames, units and normalization visible.
- **Readability over cleverness.** Prefer small focused modules, descriptive names, straightforward expressions and a single-line XML documentation comment (`///`) for every function. A medical physicist familiar with the domain should be able to follow the logic without mastering advanced language idioms.
- **Composition over speculative abstraction.** Reuse well-defined, tested functions. Introduce an abstraction when it removes demonstrated complexity, not simply because a pattern exists.
- **Preserve evidence.** Keep inputs, configuration, algorithm versions, intermediate assumptions and outputs traceable. Prefer reproducible calculations and non-destructive changes. Separate raw simulation dose, relative dose and calibrated dose.
- **Validate at the appropriate level.** Compilation checks type contracts; tests check intended software behavior; independent measurements and clinical review evaluate physical and clinical validity. A successful build is not evidence of clinical acceptance.

## An invitation to contribute

We welcome medical physicists, software engineers, researchers and contributors learning F#. You do not have to be a functional programming specialist. Start from a clinical problem, inspect the existing domain types, and make a small change with a clear explanation and test. Questions about assumptions, units and scientific interpretation are as valuable as new code.

AI-assisted contributions are welcome under the same standard as human-written changes. Provide your assistant with this philosophy and the repository's [agent instructions](AGENTS.md) before asking it to edit code. Ask it to explain the clinical intent, preserve existing behavior, identify assumptions, and report what it actually verified. Review the changes yourself. Never give an external AI service identifiable patient information, credentials or sensitive infrastructure details.

Our aim is not to maximize lines of code or enforce a language ideology. It is to make medical physics software easier to understand, extend, inspect and validate, one reliable connection at a time.

**Build shared rails for predictable workflows. Keep bicycles for the places that need flexibility. Make both accessible to the next contributor.**
