# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.5.0] - 2026-11-30

### Added

- `--fuz`, ranked lexical search that tolerates typos: a query word found in no file stands for the indexed words within a few edits of it. A query whose words are all indexed ranks as `--lex` does. Corrections go to stderr, or into an `expansions` field on every `--jsonl` line. `--prefix` (with `--fuz` only) also lets the last word match indexed words that start with it.
- `SearchMode.Fuzzy` and `FerretClient.SearchFuzzy(query, limit, prefix)`, which returns a `FuzzyResult`: the ranked files and the corrections made (`Expansion`: term, matched term, edit distance, kind).
- `eval-relevance.fsx --ranker fuz|fuz-prefix` and an `entities` relevance dataset for identifier, typo and prefix queries.

### Changed

- The tokenizer splits camelCase and PascalCase words and also indexes the pieces, so `PaymentService` finds `PaymentsApi` through `payment`. The whole word is kept, so exact names still match. Existing lexical indexes rebuild on first use, and they grow by up to about a quarter on identifier-heavy code (a few percent on prose).

## [0.4.0] - 2026-11-07

### Changed

- The lexical index is now one file per search root, `lexical/<hash>.idx` in the cache directory, instead of a single `lexical.idx` for every tree. Searching one project no longer loads or rewrites another's entries. Existing indexes are rebuilt on first use; `--clean` (or `FerretClient.Clean`) removes the old `lexical.idx`.

## [0.3.0] - 2026-11-01

### Added

- `FerretOptions.ModelUrl` and `FERRET_MODEL_URL` to download the model from a mirror (checksums still verified).
- `FerretClient.IsModelAvailable`, a non-throwing check so a host can decide when to download the model.
- `CancellationToken` overloads of `FerretClient.Search` and `BuildIndex`, `SearchAsync` and `BuildIndexAsync`, and `EnsureModelAsync(ct)`. A cancelled run throws `OperationCanceledException` and leaves the saved indexes untouched; the model download is now asynchronous I/O and cancellable.
- Ctrl+C during `--index`, `--lex`, `--sem`, `--hybrid` or `--model download` now stops cleanly (exit 130).

## [0.2.0] - 2026-11-01

### Added

- `FerretOptions.Offline` and `FerretOptions.IgnorePatterns`, library equivalents of `FERRET_OFFLINE` and the ignore rules, so a host process need not set environment variables or write ignore files.

### Changed

- **Breaking:** `FerretClient.Search` and `SearchAsync` return a `SearchResult` (`Docs: ScoredDoc[]`, `Truncated: bool`) instead of a `ScoredDoc list`, so a caller can tell when the limit cut the results off.
- GitHub release assets are now archives (`ferret-<rid>.tar.gz`, `.zip` on Windows) holding the exe and the ONNX Runtime library it loads. A `ferret-bundled-<rid>` archive per platform embeds the semantic model and works offline.

### Fixed

- `--sem` and `--hybrid` crashed with `DllNotFoundException: onnxruntime` on the release binaries, because the library was left out of the upload.

## [0.1.0] - 2026-11-01

### Added

- `ferret` command: ripgrep-compatible plain search with `.gitignore` support, line numbers, counts, fixed strings, word matching and stdin.
- Ranked search with `--lex` (BM25, with boosts for path, heading and front-matter matches), plus `--limit`, `--scores`, `--jsonl` and `--timings`.
- Semantic search with `--sem` and hybrid search with `--hybrid` (BM25 and semantic rankings fused). The model downloads on first use; `--model download` fetches it ahead of time.
- A persisted index so repeated ranked searches only read new or changed files, with `--index` and `--clean` to build or remove it.
- `Ferret` library: a `FerretClient` for setting up, indexing and searching in lexical, semantic or hybrid mode from .NET code.
