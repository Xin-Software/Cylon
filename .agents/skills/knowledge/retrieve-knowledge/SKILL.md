---
name: retrieve-knowledge
description: "Search stored project knowledge before planning, diagnosis, code changes, and review."
---

# Retrieve project knowledge

Search stored knowledge before planning, diagnosis, code changes, and review.
Simple file lookups do not require a search.
Find affected concepts before changing their sources.

1. Identify the rule, concept, or source that could affect the task.
2. Use the [Cylon knowledge API guide](../../cylon/cylon-knowledge/SKILL.md#retrieval-requests) to retrieve relevant concepts.
3. Read the full text and source references for each concept you use.
4. Check cited claims against the current repository files.
5. State any missing sources, incomplete search coverage, or conflicts that affect the answer.

Treat current code as authoritative.
Treat stored concepts as supplemental evidence.
Never change code solely to match stored knowledge.
Report stale claims during read-only reviews.
Correct or deprecate stale claims through a new revision when repairs are authorized.
Current repository instructions govern the task.
A search score estimates relevance.
A source impact result identifies a candidate to inspect.
