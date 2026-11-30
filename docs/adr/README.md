# Architecture decision records

Short records of choices that shaped Ferret and the reasons for them. The first four were written after the fact (7 Nov 2026) from the design docs, the research notes and the proof of concept, so their dates are when they were recorded, not when the decision was made.

| ADR | Decision |
|---|---|
| [0001](0001-semantic-model.md) | One fixed semantic model: `bge-small-en-v1.5`, int8 |
| [0002](0002-model-delivery-and-builds.md) | Download the model on first use; ship a downloading and a bundled build |
| [0003](0003-ripgrep-compatibility.md) | Plain mode is ripgrep-compatible; ranked modes are explicit additions |
| [0004](0004-index-design.md) | Indexes are disposable, per-root caches synced on query |
| [0005](0005-fuzzy-search.md) | `--fuz` expands missing query terms against the index vocabulary; `--prefix` adds prefix matching |

Format: Context, Decision, Alternatives, Consequences. Superseded records stay, with a status line pointing at the replacement.
