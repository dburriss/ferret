# Query router models

Status: Research (2026-11-15). Desk research from search results and model cards only. Nothing was downloaded, run or benchmarked.

## Question

Ferret picks a search mode (lexical, semantic, hybrid) per query. Could a cheap model classify a query ("architecture or code question?") so a caller, or the CLI, can route it? Is there an ONNX port of something like Kev that fits Ferret's existing ONNX runtime path (ADR-0001, ADR-0002)?

## Summary

- There is no usable standalone ONNX port of Kev-0.8B.
- Zero-shot NLI models (DeBERTa-v3 small) exist as quantized ONNX, and fit Ferret's runtime. Labels are free text, so they are configurable.
- Rule-based routers (cqs, trusty-search, collet) show the labels people use for code search. A heuristic is the baseline any model must beat.
- Recommendation: a model-agnostic router interface, a heuristic default, an NLI ONNX backend as the first model option. Run a spike before building (see below).

## Kev-0.8B

[jaredpalmer/kev-0.8b](https://huggingface.co/jaredpalmer/kev-0.8b): Apache-2.0 decision model. Qwen3.5-0.8B-Base (frozen) plus a rank-16 LoRA adapter (11.3M parameters) and a pointer head that scores each option against the question, then softmax with one calibration temperature (T = 2.35). It reads a document plus typed questions (`choice`, `score`, yes/no) and returns calibrated probabilities in one forward pass, with no generation. Validated to 8,192 tokens.

The card says it is not for chat, summarisation or tool-call routing ("below chance"), and is English-only. Out-of-domain accuracy is 0.697 on a locked test. Query routing is close to tool-call routing, so assume nothing without measuring.

Formats found:

| Format | Source | Notes |
|---|---|---|
| Safetensors + PEFT | upstream | Needs a Python or Torch stack. |
| GGUF Q8_0 | [espetro/kev-0.8b-gguf](https://huggingface.co/espetro/kev-0.8b-gguf) | Pointer head and temperature baked in. Packed by a custom `kev_pack.py` in a llama.cpp fork, so likely needs that fork to run. |
| GGUF (Q6_K recommended) | [turintech/Kev-0.8B-Artemis](https://lmstudio.ai/turintech/kev-0.8b-artemis) | Matched BF16 on 95.1% of 200 cases (vendor figure). Meant for a `/v1/systemone` endpoint, not chat. |
| ONNX fp32 | [ollaya-dev/kev](https://huggingface.co/ollaya-dev/kev) | See below. |

The Ollaya repo holds no weights. Its ONNX graphs reference upstream weight files by byte offset, and `ollaya pull` downloads and sha256-verifies them from pinned commits. It ships `model-fp32.onnx`, `decision.json` (sequence layout, special tokens) and `calibration.json`. So the graph is not a self-contained ONNX file, and it ties Ferret to the Ollaya tool and its layout. The card does not describe the input/output signature or how the pointer head is exported. Size is not stated, but fp32 at 0.8B parameters is about 3 GB. No quantized ONNX was found.

Conclusion: Kev would need either llama.cpp (a new native runtime) or a multi-GB fp32 graph with an extra tool. Both are poor fits for an optional CLI feature.

## ONNX alternatives

Zero-shot classification with NLI models: the model scores (query, "This is about {label}") pairs for entailment, so the labels are plain text and can come from CLI config.

| Model | Notes |
|---|---|
| [Xenova/nli-deberta-v3-small](https://huggingface.co/Xenova/nli-deberta-v3-small) | Quantized version of `cross-encoder/nli-deberta-v3-small` (base `microsoft/deberta-v3-small`). `onnx/` has full 568 MB, fp16 284 MB, quantized 172 MB (sizes from search results). Card states no licence. |
| [Xenova/nli-deberta-v3-xsmall](https://huggingface.co/Xenova/nli-deberta-v3-xsmall) | Smaller sibling. fp16 ONNX uploaded March 2024. |
| [onnx-community/deberta-small-long-nli](https://huggingface.co/onnx-community/deberta-small-long-nli) | Base `tasksource/deberta-small-long-nli`. Card shows zero-shot usage; context length, size and licence not stated. |

Other classifiers, fixed labels (not zero-shot):

| Model | Notes |
|---|---|
| [Tenrec Intent Router](https://huggingface.co/veritiana-ai/tenrec-intent-router) | About 151 KB: hashed features, MatMul, softmax over 100 intents, ONNX opset 13. Shows a tiny head works for intent, but the labels are not ours. |
| [sqry-nl](https://docs.rs/crate/sqry-nl/15.0.1/source/src/classifier/mod.rs) | MiniLM-L6-v2 ONNX intent classifier (Rust). Reference for the pipeline. |
| [prvn-ramesh/query-classifier-onnx](https://huggingface.co/prvn-ramesh/query-classifier-onnx) | ModernBERT-large, decides if a query needs an AI answer. Wrong label set. |

Caveats for NLI zero-shot:
- Cost is one forward pass per label, so latency grows with the label count. Fine for 2 to 4 labels.
- DeBERTa-v3 needs a SentencePiece tokenizer. Ferret's embedder uses WordPiece via `Microsoft.ML.Tokenizers`, so this adds a tokenizer path. Check that `Microsoft.ML.Tokenizers` can load the DeBERTa vocab.
- Licences are undeclared on the Xenova repos. Derive from the upstream cards (the existing bge ADR took the same approach) and check them before shipping anything.

## Prior art: rule-based routers

- [collet](https://docs.rs/crate/collet/0.1.0/source/src/repo_map/bm25/query.rs): Code / Docs / Skip, checking docs keywords (README, comment, architecture) before code keywords.
- [cqs](https://docs.rs/crate/cqs/1.26.0/source/src/search/router.rs): classifies intent (identifier lookup, structural, behavioural) and picks a retrieval strategy.
- [trusty-search](https://docs.rs/crate/trusty-search/0.3.27/source/src/core/classifier.rs): regex classifier. A PascalCase identifier with no intent verb is most often a symbol lookup.

None of these found a learned model necessary, which is the main argument for a heuristic default.

## Implications for Ferret

- Model handling is currently fixed (ADR-0001: one bge model, no selection). A configurable router needs a second model slot, and the locator, download, bundling and licence-notice work from ADR-0002 apply to it.
- Keep the router in `Ferret` behind an interface, not in `Ferret.Semantic`, so users who never download a model pay nothing.
- Ripgrep-compatible CLI behaviour must not change. Routing is opt-in, for example a flag or config key, never on by default.

## Proposed spike

1. Label the 42 `fsharp-docs` queries (`tests/corpus/relevance/fsharp-docs/queries.json`) with the best mode (lex, sem, hybrid), using the per-mode nDCG that the eval already produces.
2. Score a heuristic router (quoted or identifier-like, then lexical; natural-language question, then hybrid) against those labels.
3. Score `nli-deberta-v3-small` (quantized) zero-shot against the same labels. Record accuracy, latency per query and cold-start time.
4. Compare end-to-end nDCG@10 of routed search against fixed hybrid. A router that does not beat fixed hybrid is not worth shipping.
5. Only if NLI clearly beats the heuristic, write an ADR for a second model slot.

Kev is out of scope for the spike unless a quantized, self-contained ONNX or a supported llama.cpp path appears.

## Open questions

- Is 42 queries enough to distinguish routers? Likely not for small differences. SciFact and NFCorpus have no mode labels.
- Does routing between lex, sem and hybrid matter, given hybrid already fuses both? The gain may be mostly in skipping the semantic cost on exact queries, which is a latency win, not a relevance win.
- Should the router only emit a label, leaving the mode choice to the caller? That is the more general building block.
