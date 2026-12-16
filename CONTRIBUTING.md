# Contributing

Welcome. Medical physics knowledge, scientific review, documentation, test cases and software improvements are all valuable contributions. You do not need to be an F# expert to participate.

Start with [our Copenhagen design philosophy](PHILOSOPHY.md) and [code of conduct](CODE_OF_CONDUCT.md), then read [the development guide](docs/development.md). If you use an AI coding assistant, give it [AGENTS.md](AGENTS.md) as well as the philosophy before it changes code.

1. Describe the problem, intended behavior and clinical assumptions. For numerical changes, include units, coordinate conventions and reference evidence where available.
2. Work on a separate branch or fork where access permits. Keep changes small and focused, and preserve existing workflows.
3. Use synthetic data and isolated local test environments. Never share identifiable patient data, credentials or institution-specific secrets.
4. Add focused tests, including expected failure cases and regression tests for changed behavior. Run the documented build and test commands.
5. Propose the change for review with a summary of the design, checks actually performed, known limitations and any AI assistance relevant to reviewing the change.

Clinical and scientific validation is distinct from software verification. Do not use this development preview for clinical treatment decisions. See [release readiness](docs/release-readiness.md) for research and deployment boundaries.

Contributions are subject to repository access, applicable permissions and the project's licensing arrangements; do not assume a redistribution license has been granted.
