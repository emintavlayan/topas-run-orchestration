# The Copenhagen approach to medical physics software

## Railways for the core, bicycles for the edges

Inspired by Copenhagen's transport network, we build predictable shared routes for central workflows, while retaining the flexibility of bicycles for individual destinations. In software, our functional core provides the rails, while practical interfaces to external systems provide the bicycles.

Our purpose is to make medical physics software understandable, inspectable and collaborative, not to promote one programming paradigm at the expense of another.

## What we use and why

- **Functional programming:** We compose predictable functions so scientific calculations can be understood, tested and reused independently.
- **Domain-driven design (DDD):** We model software around medical physics concepts so physicists and developers can discuss the same problems in the same language.
- **Type-driven design:** We express domain constraints in types so the compiler can help detect incompatible operations before execution.
- **Railway-oriented programming (ROP):** We represent success and failure explicitly so workflows can proceed predictably without hiding errors.
- **Explicit, exhaustive pattern matching:** We deliberately spell out clinical alternatives, even when shorter functional idioms are available, so medical physicists with different levels of programming experience can follow and review the decisions.
- **Functional core, imperative shell:** We separate scientific calculations from external interactions so the core remains independently testable while benefiting from the .NET ecosystem.
- **Clinical readability:** We favor understandable names and straightforward code over concision for its own sake so coding and non-coding physicists can participate in reviewing scientific logic.
- **Scientific verification:** We distinguish software correctness from physical and clinical validity so neither a successful build nor a passing test is mistaken for clinical acceptance.

These are shared design intentions, not a prescription for every implementation detail. Improvements are welcome when they preserve or strengthen scientific clarity, correctness and maintainability.

## Everyone has a place

Medical physicists, software developers, researchers and people without programming experience are welcome to contribute questions, clinical reasoning, measurements where appropriately shareable, synthetic test cases, documentation and code. AI-assisted contributions are welcome under the same standards of human review and scientific accountability.

See our [code of conduct](CODE_OF_CONDUCT.md), [contribution guide](CONTRIBUTING.md) and [AI contributor guidance](AGENTS.md).

**Shared rails for predictable workflows; bicycles for the places that need flexibility.**
