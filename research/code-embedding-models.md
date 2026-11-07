# Code Embedding Models

Status: Desk research, nothing built or measured yet. Candidate figures come from model cards and search snippets and are not independently verified.

## Question

Ferret's semantic ranker uses one fixed model, `bge-small-en-v1.5` (int8 ONNX, 384 dimensions, about 32 MB). The driver for change is searching source code. Which code embedding models are viable, what would adopting one force in Ferret, and how do we decide whether it is worth it?

## Current state

- The model is hard-coded in `ModelLocator.fs` (`ModelId`, download URL, SHA-256 hashes) and `Embedder.fs` (`Dimension = 384`, `maxTokens = 512`, BERT WordPiece tokenizer with lowercasing, masked mean pooling).
- `SemanticSearch.sync` discards a snapshot when `ModelId` or `Dimension` differs, so switching models already rebuilds the index.
- Queries are embedded as plain text, with no prefix. BGE v1.5 recommends `Represent this sentence for searching relevant passages: ` on queries. Worth checking separately on the current model.
- `Chunker.fs` splits by heading, then paragraph, then line or word. This suits markdown, not code.
- All relevance sets are prose: SciFact, NFCorpus and the F# docs (`benchmarks/relevance-baseline.json`).

## Candidates

| Model | Size | Notes |
|-------|------|-------|
| [CodeRankEmbed](https://huggingface.co/nishparadox/CodeRankEmbed-onnx-int8) (137M) | ~138 MB int8 ONNX | Community int8 build that runs on ONNX Runtime alone. Reported CoIR 60.1. A [fp32 single-file export](https://huggingface.co/zuliaio/coderankembed-onnx) also exists. Natural-language-to-code bi-encoder. |
| [jina-embeddings-v2-base-code](https://huggingface.co/jinaai/jina-embeddings-v2-base-code/commits/main/onnx/model_quantized.onnx) | 162 MB official quantized (642 MB fp32) | Apache-2.0, 8k context. A [community int8 variant](https://huggingface.co/therealbrandonh6k/jina-embeddings-v2-base-code-bgrep-int8) reports a small quality drop from its quantization (NDCG@10 0.798 to 0.762 on a small Rust set). |
| [CodeEmbed](https://huggingface.co/divakantpandey/code-embed) (≤130M) | Dynamic int8 | 8k context, Matryoshka dimensions. About 20.8 ms per snippet on a laptop CPU, self-reported. |
| [SFR-Embedding-Code-400M_R](https://huggingface.co/Salesforce/SFR-Embedding-Code-400M_R) | ~400M | CoIR average 61.9, against 54.4 for CodeSage-Small (130M). Probably too big for Ferret. |
| [EmbeddingGemma](https://huggingface.co/onnx-community/embeddinggemma-300m-ONNX) (300M) | ONNX export available | General model with a code-retrieval prompt. Licence is more restrictive; check before considering. |
| [LateOn-Code](https://huggingface.co/lightonai/LateOn-Code) (edge: 17M) | Tiny | Multi-vector (ColBERT-style). Needs a different index design, so not a drop-in. |

Shortlist: **CodeRankEmbed** and **jina-embeddings-v2-base-code**. Both are standard single-vector encoders, 4 to 5 times the size of the current model.

CoIR scores are not comparable across tables from different sources. Treat them as a filter, not a ranking.

## What adoption forces in Ferret

1. **Model spec as data.** Tokenizer, pooling, query and passage prefixes, dimension and max tokens must move out of constants in `Embedder.fs` and `ModelLocator.fs` into a `ModelSpec`.
2. **Tokenizer.** Neither shortlisted model is confirmed to use a BERT `vocab.txt`. If they ship `tokenizer.json` (BPE or SentencePiece), `BertTokenizer.Create` will not load them. `Microsoft.ML.Tokenizers` has other tokenizer types; each must be checked token-for-token against the reference implementation.
3. **Prefixes.** CodeRankEmbed expects a query prefix; take the exact string from its model card. The index must record the spec, so a prefix change also rebuilds it.
4. **Chunker.** Code needs boundaries at functions, types or blank-line-and-indent blocks, not headings. With 8k context, whole-file embedding is possible, but [chunks-vs-files-findings.md](chunks-vs-files-findings.md) found chunking won on docs and that may not transfer.
5. **Footprint.** 138 to 162 MB against 32 MB. Embedding 768-dimension vectors doubles index size, and indexing is roughly 4 times slower or more. The bundled build would be impractical. An opt-in download (`--model code`) fits the constraint in `docs/PROJECT.md` better than replacing the default.
6. **Quantization quality.** int8 conversions differ in quality (see the Jina variants). Pin the exact file and SHA-256 per model, and measure the quantized build, not the fp32 card numbers.

## Blocker: no code evaluation set

Existing benchmarks are prose, so they cannot show whether a code model helps. Needed before comparing models:

- **Corpus:** a pinned repo, ideally F# plus one other language. Ferret's own source is the cheapest. `dotnet/runtime` is already a perf corpus but is large.
- **Queries:** about 40 hand-written queries with graded labels, in the style of `tests/corpus/relevance/fsharp-docs/queries.json`. Types: `question` ("where do we retry failed downloads"), `identifier` (`ModelLocator`), `concept` ("cache invalidation").
- **Metric:** nDCG@10 per type via `eval-relevance`, for `--lex`, `--sem` and `--hybrid`.

## Expectation to test

Identifier queries are mostly a lexical win, so a code model should not replace BM25. The likely headline is `--hybrid` with a code model beating `--lex` on `question` and `concept` queries while matching it on `identifier`. The eval must report all three modes per query type so a regression on identifiers is visible.

## Plan

1. Build the code eval set. Nothing else can be judged without it.
2. Baseline the current model on it (lex, sem, hybrid). Try the BGE query prefix at the same time.
3. Spike on a branch: a `ModelSpec`, then CodeRankEmbed and Jina behind it. Report nDCG per type, indexing time, index size and cold-start time.
4. Productise only if a candidate clearly wins: a `--model` flag and registry, opt-in download with per-model hashes, and a code-aware chunker as a separate piece of work.

## Open questions

- Which languages matter? This decides the corpus and the chunker.
- Is a 140 to 160 MB opt-in download acceptable, or must the code model stay near 32 MB? If it must, the shortlist is empty and the answer may be a small general model plus a better chunker.
- Do exact tokenizer files and licences for CodeRankEmbed and Jina check out? Not verified yet.
