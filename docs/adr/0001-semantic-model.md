# 0001. One fixed semantic model: bge-small-en-v1.5, int8

- Status: Accepted (recorded post hoc, 2026-11-07)
- Evidence: the proof of concept (`ws/temp/ffind`, outside this repo), `research/chunks-vs-files-findings.md`

## Context

Ferret needs embeddings for `--sem` and `--hybrid`. They must run offline, in-process, in .NET, with no service. Startup matters because the CLI is one-shot: a search process has to load the model every time.

## Decision

Use `BAAI/bge-small-en-v1.5` as ONNX, int8-quantised (`model_quantized.onnx`, about 32 MB) with its `vocab.txt`. Run it with ONNX Runtime on CPU, WordPiece tokenising via `Microsoft.ML.Tokenizers`, masked mean-pooling, L2 normalisation, 512-token truncation. The model is fixed; there is no model selection.

Related choices made in the PoC and kept:

- Chunks are 256 tokens, below the 512 limit, because smaller chunks localise better.
- No query instruction prefix. bge recommends one for short queries; it did not help on the eval (see below).
- Embed one chunk at a time (batch size 1).

## Evidence

From the PoC (30 files, 4 queries; macOS arm64, .NET 10):

- int8 and fp32 gave identical rankings on all queries. Mean cosine between int8 and fp32 embeddings was 0.9984 (min 0.9977). fp32 is 133 MB, about four times the size.
- Quality matched or slightly beat `ck` 0.7.11, which uses the same model family.
- A whole `search` process took about 150 ms on JIT, 100 ms on Native AOT and 74 ms with start-up work, against about 141 ms for `ck --sem`.
- The query prefix made no difference or was slightly worse (noise-level).
- Batching embeddings gave about 5% on real fixtures. With dynamic int8 quantisation one activation scale is shared per batch, so a chunk's vector depends on its batch companions (cosine 0.9986–0.9995 against unbatched). The fp32 model has no such effect.

## Alternatives

- **fp32 model.** No measured quality gain, four times the size. Rejected.
- **Other embedding models** (larger, code-specialised, multilingual). Not evaluated. The PoC brief put multi-model out of scope, and no model comparison exists in the repo. Treat "bge-small is best" as unproven; the claim is that it is small, fast enough and good enough.
- **A remote embedding service.** Violates the offline, no-service constraint.

## Consequences

- Semantic quality is bounded by a small English-only model. Non-English text is poorly served.
- Batch size stays at 1 so an incremental index gives the same vector for a chunk no matter when it was embedded. Faster indexing through batching would need the fp32 model or a per-chunk scale.
- Changing the model means rebuilding every semantic index. The index version must change with it (see [0004](0004-index-design.md)).
- The eval behind this is small: tiny corpora, queries and labels written by the same person. It shows no visible loss from int8, not no loss. The relevance harness (`eval:relevance`) now baselines lexical scores only, so semantic quality has no regression guard yet.

### Licence

The upstream model is MIT. Ferret downloads the ONNX export from `Xenova/bge-small-en-v1.5` on Hugging Face (`ModelLocator.fs`). That repo declares no licence of its own and names `BAAI/bge-small-en-v1.5` as its base model, so MIT applies by derivation, not by declaration. There is no `NOTICE` or third-party licences file in the repo yet. MIT requires the notice to accompany copies, and the bundled build embeds the model, so add one that credits BAAI and the Xenova export.
