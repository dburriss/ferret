# 0001. One fixed semantic model: bge-small-en-v1.5, int8

- Status: Accepted (recorded post hoc, 2026-11-07; pooling and query prefix re-evaluated 2026-11-14)
- Evidence: the proof of concept (`ws/temp/ffind`, outside this repo), `research/chunks-vs-files-findings.md`

## Context

Ferret needs embeddings for `--sem` and `--hybrid`. They must run offline, in-process, in .NET, with no service. Startup matters because the CLI is one-shot: a search process has to load the model every time.

## Decision

Use `BAAI/bge-small-en-v1.5` as ONNX, int8-quantised (`model_quantized.onnx`, about 32 MB) with its `vocab.txt`. Run it with ONNX Runtime on CPU, WordPiece tokenising via `Microsoft.ML.Tokenizers`, masked mean-pooling (bge was trained with CLS pooling; see below), L2 normalisation, 512-token truncation. The model is fixed; there is no model selection.

Related choices made in the PoC and kept:

- The PoC used 256-token chunks. Ferret now uses a 480-token budget (the model limit is 512), with the title and heading breadcrumb counted inside it and prefixed to each chunk's embedded text.
- No query instruction prefix. bge recommends `Represent this sentence for searching relevant passages: ` on queries; it did not help on the eval (see below).
- Embed one chunk per call (batch size 1), in parallel across chunks.

## Evidence

From the PoC (30 files, 4 queries; macOS arm64, .NET 10):

- int8 and fp32 gave identical rankings on all queries. Mean cosine between int8 and fp32 embeddings was 0.9984 (min 0.9977). fp32 is 133 MB, about four times the size.
- Quality matched or slightly beat `ck` 0.7.11, which uses the same model family.
- A whole `search` process took about 150 ms on JIT, 100 ms on Native AOT and 74 ms with start-up work, against about 141 ms for `ck --sem`.
- The query prefix made no difference or was slightly worse (noise-level). Superseded by the pooling and prefix eval below.
- Batching embeddings gave about 5% on real fixtures. With dynamic int8 quantisation one activation scale is shared per batch, so a chunk's vector depends on its batch companions (cosine 0.9986–0.9995 against unbatched). The fp32 model has no such effect.

### Pooling and query prefix (2026-11-14)

bge-v1.5 is trained with CLS pooling and recommends the query prefix above; Ferret used neither. Both were tried on the relevance sets with the semantic ranker (`eval:relevance --ranker sem`), switched by environment variables in a throwaway worktree. nDCG@10:

| Pooling + query prefix | fsharp-docs (42 q) | SciFact (300 q) | NFCorpus (323 q) |
|---|---|---|---|
| **mean, no prefix (current)** | 0.884 | 0.707 | 0.349 |
| mean + prefix | 0.888 | 0.695 | 0.350 |
| CLS, no prefix | 0.883 | 0.708 | 0.340 |
| CLS + prefix (bge's recommended setup) | 0.892 | 0.711 | 0.346 |

- Every variant is within about 0.01 of the current setup, which is noise at these sizes. Recall@100 moved by −0.011 to +0.002.
- The prefix depends on pooling: under mean pooling it costs SciFact 0.012 (its queries are claims, not questions), under CLS it gains 0.003.
- On fsharp-docs the prefix helps questions and hurts keyword queries (CLS: questions 0.748 → 0.797, keyword 0.957 → 0.935; 16 and 20 queries).

Recommendations:

- Keep mean pooling and no prefix. Changing pooling changes every document vector, so it needs a new model id and rebuilds every semantic index; a gain of under 0.01 does not pay for that.
- If pooling changes for other reasons (fidelity to the upstream model, a model swap), adopt CLS and the prefix together, not one alone.
- Do not apply the prefix only to question-shaped queries: the only evidence for it is 16 queries.

## Alternatives

- **fp32 model.** No measured quality gain, four times the size. Rejected.
- **Other embedding models** (larger, code-specialised, multilingual). Not evaluated. The PoC brief put multi-model out of scope, and no model comparison exists in the repo. Treat "bge-small is best" as unproven; the claim is that it is small, fast enough and good enough.
- **A remote embedding service.** Violates the offline, no-service constraint.

## Consequences

- Semantic quality is bounded by a small English-only model. Non-English text is poorly served.
- Batch size stays at 1 so an incremental index gives the same vector for a chunk no matter when it was embedded. Faster indexing through batching would need the fp32 model or a per-chunk scale.
- Changing the model rebuilds every semantic index: the model id (`bge-small-en-v1.5-int8`) is stored in the index and in the model cache path (see [0004](0004-index-design.md)).
- The eval behind this is small: tiny corpora, queries and labels written by the same person. It shows no visible loss from int8, not no loss. The relevance harness (`eval:relevance`) now baselines lexical scores only, so semantic quality has no regression guard yet.

### Licence

The upstream model is MIT. Ferret downloads the ONNX export from `Xenova/bge-small-en-v1.5` on Hugging Face (`ModelLocator.fs`). That repo declares no licence of its own and names `BAAI/bge-small-en-v1.5` as its base model, so MIT applies by derivation, not by declaration. There is no `NOTICE` or third-party licences file in the repo yet. MIT requires the notice to accompany copies, and the bundled build embeds the model, so add one that credits BAAI and the Xenova export.
