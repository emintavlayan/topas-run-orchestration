# Instructions for human and AI-assisted development

Read [PHILOSOPHY.md](PHILOSOPHY.md) and [the developer guide](docs/development.md) before changing code. Follow the repository's existing architecture and build/test commands.

## Working agreements

- Inspect the relevant domain types, existing functions, tests and call sites before implementing. Reuse existing behavior; do not create competing implementations without a reason.
- Keep domain logic in small F# modules. Use immutable values and pure functions by default; put I/O and mutation at workflow boundaries. .NET objects and contained performance-oriented mutation are legitimate where justified.
- Prefer explicit domain types, discriminated unions, units of measure, validated construction and exhaustive `match value with` expressions. Write each clinical alternative explicitly; do not hide missing cases behind wildcard branches.
- Use `Result<'T, string>` for expected failures and FsToolkit.ErrorHandling computation expressions where appropriate. Preserve meaningful error context. Do not convert invalid or absent data to plausible defaults.
- Use descriptive clinical English for names. Give every function a single-line `///` documentation comment. Prefer readable code over terse idioms and unnecessary abstractions.
- Keep changes scoped. Preserve established features, public contracts, data formats and deployment identifiers unless a change is explicitly intended. Avoid unrelated refactors.
- Never silently change dose units, calibration, coordinate frames, scoring assumptions, geometry or normalization. Make changes explicit and add relevant regression tests.
- Preserve raw inputs and outputs. Never commit patient identifiers, clinical data, credentials or local infrastructure secrets; use synthetic fixtures.
- Run the relevant tests and build checks described in the developer guide. Do not claim that unrun checks passed. Report limitations, assumptions, failed checks and any change in behavior.
- Do not deploy, merge to production, or submit real simulation jobs without the maintainer's authorization. Treat research outputs as research, not clinical approval.

## Before proposing a change

Explain the clinical or technical problem, how the change fits the architecture, what existing behavior is preserved, and what evidence supports it. Include the tests run and remaining limitations. Human review remains required for AI-generated contributions.

For public contribution and local testing, see [CONTRIBUTING.md](CONTRIBUTING.md) and [release readiness](docs/release-readiness.md).
