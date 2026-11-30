# 0005. `--fuz` expands missing query terms against the index vocabulary; `--prefix` adds typing-style prefix matching

- Status: Accepted and implemented (2026-11-30)

## Context

Lexical search matches exact stemmed tokens. A typo (`paymnt`) or a half-typed word (`paym`) matches nothing, and the caller has to guess again. For an agent that is an extra call. The consumer case that prompted this is a catalogue of entity names where a failed `find` costs a retry.

Identifier splitting ([0004](0004-index-design.md) tokeniser, `NormaliserVersion` 2) already fixed names that do not exist verbatim (`PaymentService`). What is left is misspelt and partial words. Synonyms and vocabulary mismatch (`block dodgy orders` for a fraud app) are semantic search's job, not this one's.

Policy stays with the consumer: when to suggest, how large a margin over the runner-up justifies accepting a candidate. Ferret supplies scored candidates and says what it corrected.

## Decision

`--fuz` is a ranked mode next to `--lex`, `--sem` and `--hybrid` (`SearchMode.Fuzzy` in the library). It is BM25 where some query terms are replaced by near-miss terms from the index vocabulary.

- **Terms.** The query goes through the normal tokeniser. A term that is in the vocabulary is used as is, so a query whose terms all exist ranks exactly as `--lex` does.
- **Expansion only for missing terms.** A term absent from the vocabulary expands to indexed terms within an edit budget (Damerau-Levenshtein, scaled by length as in Lucene AUTO: up to 3 characters 0 edits, 4-5 characters 1, 6 or more 2). Terms with digits are not expanded. At most 10 expansions are kept per term: nearest first, then higher document frequency.
- **No prefix matching by default.** `--fuz` alone corrects typos only. A half-typed word that is not in the vocabulary is not expanded to its completions, so the outcome never depends on whether some other document happens to contain that fragment as a word.
- **`--prefix`, a modifier on `--fuz`.** With it, the last query term also matches indexed terms that start with it, whether or not the term itself exists (search-as-you-type): `pay` finds `payment`, `payments` and `paymentsapi`. Minimum 3 characters, same expansion cap, and a prefix match weighs 0.25 against 1 for an exact match, so an exact hit always outranks a prefix hit. (0.5 was tried first and cost 0.034 nDCG@10 on `fsharp-docs`; 0.25 costs nothing there and keeps the `prefix` type at 0.94, see Evaluation.) `--prefix` without `--fuz` is an error. Because it changes the ranking of correct queries, it is opt-in. The edit-distance rules above still apply: a last word that is missing from the index gets both its edit and its prefix expansions.
- **Scoring.** Each expansion has weight `1 - d/len` for an edit distance of `d`, and a lower fixed weight for a prefix match. A document scores a query term as the best `weight * bm25(expansion)` over its expansions (for the last term under `--prefix`, the exact term and its prefix matches), not the sum, so one typo is not counted several times. Field boosts apply through the original term.
- **Lookup.** Brute force over the vocabulary with a length filter and an early-exit bounded distance. No automaton, BK-tree or SymSpell until measurement shows a need.
- **Vocabulary.** The union of the terms in each file's entry. It needs the full snapshot, so `--fuz` calls `Load` rather than `IQueryIndexStore.LoadFor`. With `--no-index` every file is read anyway. A persisted vocabulary section (a `FormatVersion` bump) is deferred and fits the inverted index planned in ADR 0004.
- **Reporting.** Output shows what was corrected (`paymnt -> payment`, `paym -> payment*`), and, with `--jsonl`, every line carries an `expansions` array (absent when nothing was corrected; stderr stays quiet in that mode) of `{term, matched, distance, kind}` where kind is edit or prefix. The library has `FerretClient.SearchFuzzy(query, limit, prefix)`, returning the `SearchResult` plus that list, so `SearchResult` and `ScoredDoc` do not change for the other modes.
- **Ripgrep compatibility.** Plain mode is untouched ([0003](0003-ripgrep-compatibility.md)). `--fuz` is an explicit addition.

## Evaluation

- `eval-relevance.fsx` gets `--ranker fuz` and `--ranker fuz-prefix`, each with its own baseline file like `sem` and `hybrid`.
- The `entities` dataset is the target. Its `typo` type is 0.60 today, from partial matches only. Grow it from 5 to about 15 queries (transpositions, doubled and dropped letters, short terms), add a `prefix` type (`paym`, `delivery sl`) that only `fuz-prefix` is expected to answer, The eval harness cannot score a query with no relevant files (recall divides by zero), so the nonsense queries that must return nothing are unit tests instead.
- Under `fuz`, `exact`, `compound` and `parts` must not change, by construction. SciFact and NFCorpus may change only where a query term is missing from the corpus. Review each such change.
- Under `fuz-prefix`, those types can move. The eval decides whether the prefix weight, minimum length and cap are acceptable, and the `prefix` type must improve.
- Measured on SciFact (5,183 files, 7 MB index, warm cache): a `--fuz` query takes about 670 ms against 335 ms for `--lex`. `ferret.index.load` is about 285 ms of that, the vocabulary build 40 ms, and expansion and ranking about 20 ms. On the F# docs (164 files) it is 205 ms against 152 ms. Accepted for v1; a persisted vocabulary or inverted index would remove most of the difference.

## Results

`entities` (53 queries), nDCG@10 by type:

| Type | `--lex` | `--fuz` | `--fuz --prefix` |
|---|---|---|---|
| exact, compound, parts | unchanged | unchanged | unchanged |
| typo (15) | 0.737 | **1.000** | 1.000 |
| prefix (8) | 0.475 | 0.475 | **0.936** |
| vocab (4) | 0.678 | 0.658 | 0.658 |
| overall | 0.814 | 0.887 | 0.956 |

`vocab` drops slightly because a query word that is in no file (`dodgy`, `late`) is now matched to near-miss words. Other datasets, nDCG@10 under `--lex`, `--fuz` and `--fuz --prefix`: SciFact 0.673, 0.672, 0.672; NFCorpus 0.322, 0.325, 0.325; F# docs 0.874, 0.874, 0.873. All-exact queries rank identically to `--lex` (a unit test checks scores and order).

## Alternatives

- **Prefix matching only when the last term is missing, with no flag.** Keeps the all-exact guarantee, but `find pay` would stop working as soon as any document contained the word `pay`, so results would depend on the corpus.
- **Prefix matching always on in `--fuz`.** Stable and what interactive users expect, but it changes the ranking of correct queries and adds noise for short terms (`api`, `sku`, `id`).
- **Expand every term.** More tolerant, but rankings change for correct queries and short common terms flood the results.
- **Trigram index.** Handles substrings, but `paymnt` and `payments` share too few trigrams, and the index is much larger.
- **SymSpell or a Levenshtein automaton.** Faster lookup at a cost in index size or complexity that vocabularies of this size do not need.
- **Fuzzy in the consumer only.** Needs vocabulary access Ferret does not expose, and duplicates its tokeniser. Fine for a small name list, which a consumer can still do without Ferret.
- **A modifier on `--lex`** (`--lex --fuzzy`). Fewer modes, but fuzzy is not first class and hybrid cannot select it cleanly.
- **Fields on `ScoredDoc` for the corrections.** One return type, but it changes a type every mode shares.

## Consequences

- Prefix matching is an explicit opt-in, so consumers that type partial names must pass `--prefix`.
- A typo that is itself a real word (`form` for `from`) is not corrected.
- `--fuz` loads the whole index on every query, so its cost grows with the tree.
- Ranking inside an expansion set depends on the weights, which are tuned on a synthetic dataset. Treat them as a starting point.
- Scores are raw BM25, so a consumer's margin rule should compare ratios against the runner-up.
