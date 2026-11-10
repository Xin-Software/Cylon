---
okf_version: "0.2"
---

# Cylon knowledge bundle

* [Cylon overview](overview.md) - Purpose, state, and layout of the Cylon repository.

# Sections

* [Architecture](architecture/) - Solution layout, project references, and package management.
  * [SQLite knowledge corpus](architecture/knowledge-corpus.md) - Local corpus storage, retrieval, relationships, and indexing.
* [Results library](results/) - The Xin.Libs.Results types for explicit success and failure values.
* [Application framework](framework/) - The Xin.Libs.Framework CQRS buses, middleware, events, and unit of work.
* [Domain](domain/) - The Cylon.Domain aggregates: plans, work items, work actors, and work executions.
* [Conventions](conventions/) - Coding, documentation, and testing conventions for this repository.
  * [Agent workflows](conventions/agent-guidelines.md#cylon-workflows) - Portable Cylon skills and adoption rules.
* [Playbooks](playbooks/) - Step-by-step procedures for common tasks.
