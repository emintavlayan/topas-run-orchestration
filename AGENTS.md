# Human and AI contributor guidance

Read [our design philosophy](PHILOSOPHY.md), [code of conduct](CODE_OF_CONDUCT.md) and [developer guide](docs/development.md) before making changes.

- Follow the existing domain model and architecture; understand the clinical intent before refactoring.
- Preserve explicit clinical alternatives and readability for interdisciplinary review; shorter code is not necessarily clearer code.
- Keep changes focused, explain any altered scientific assumptions, and preserve existing behavior unless a change is intended.
- Use synthetic test data and protect patient information, credentials and restricted material.
- Run the relevant documented checks and disclose failures, uncertainty and checks not performed.
- Obtain human review for AI-assisted changes; do not deploy or operate production systems without authorization.

For contribution procedures, see [CONTRIBUTING.md](CONTRIBUTING.md). Research software verification does not establish clinical acceptance.
