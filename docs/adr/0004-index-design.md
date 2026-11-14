# 0004. Indexes are disposable, per-root caches synced on query

- Status: Accepted (recorded post hoc, 2026-11-07)

## Context

BM25 needs per-file term statistics, and semantic search needs embeddings, which are the slow part (about 7 ms per chunk in the PoC). Re-reading everything on every query is wasteful, but Ferret must work with no service, no setup step and no stale-index surprises. It is also a drop-in for a tool that has no index at all ([0003](0003-ripgrep-compatibility.md)).

## Decision

- **Disposable.** Indexes live in a cache directory, not next to the files: `$FERRET_CACHE_DIR`, else `$XDG_CACHE_HOME/ferret`, else `~/.cache/ferret` (`%LOCALAPPDATA%\ferret` on Windows). Nothing in them is authoritative. A missing, corrupt or other-version index is rebuilt silently, and an unwritable cache directory is ignored.
- **One file per search root:** `lexical/<hash-of-root>.idx` and `semantic/<hash-of-root>.idx` (a search over several roots gets one file for that set). Projects never overwrite each other, and load cost is bounded by the tree searched.
- **Synced on query.** A ranked run walks the files, reuses entries whose stamp (size and modified time) is unchanged, re-reads new or changed files, drops entries for files that are gone, and saves only if something changed. Semantic search embeds only new or changed files. `--index` pre-builds, so the cost lands when the user chooses.
- **Entries keyed by full path.** Ignore rules are applied by the walk on every run, not baked into the cache key.
- **Versioned.** The lexical index version is `FormatVersion * 1000 + NormaliserVersion`, so changing the tokeniser, stemmer or format rebuilds. The semantic index has its own format version and also stores the model id, so a different model rebuilds it ([0001](0001-semantic-model.md)).
- **Same results.** An indexed lexical search gives results identical to `--no-index`, scores included. The index saves tokenising, not correctness.
- **Lexical index:** per file, the token count, every term frequency and the terms in boostable fields. **Semantic index:** vectors in one contiguous block, searched by brute-force scan with `max` rollup per file.

## Alternatives

- **One global lexical index.** This was the original design. It made every search load and rewrite every project's entries. Replaced in 0.4.0 by per-root files. Existing indexes rebuild on first use, and `--clean` removes the old `lexical.idx`.
- **Index stored in the project (like `.ck/`).** Pollutes the searched repo; `ck` did this and ignored `CK_INDEX_DIR`.
- **A daemon or file watcher.** Needs a running service, which Ferret avoids.
- **ANN index for vectors.** Not needed at this scale. Revisit only if a corpus passes about 100k chunks (untested); depth would then become a tuning parameter, in files rather than chunks.
- **Content hashing for change detection.** Listed as "where feasible"; the stamp is cheaper and is what is built.

## Consequences

- An edit that keeps both size and modified time is not noticed.
- A warm query still loads the whole index, so on very large trees an index may not beat `--no-index`. `--index` moves cost; it does not remove it.
- First semantic use on a big tree is slow and runs on the query path, with progress on stderr, unless pre-built.
- Disposability makes format changes cheap: bump the version and let it rebuild. No migrations or compatibility promises.
- Deleting the cache is always safe.
