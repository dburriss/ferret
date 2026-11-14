# 0002. Download the model on first use; ship a downloading and a bundled build

- Status: Accepted (recorded post hoc, 2026-11-07)
- Supersedes the PoC's choice to embed the model in the assembly.

## Context

The model ([0001](0001-semantic-model.md)) is about 32 MB, and ONNX Runtime adds 17–43 MB per platform. The PoC embedded the model as a resource (a 34 MB assembly, a 24 MB `.nupkg`) and downloaded nothing. Two groups pull the other way:

- Library users who only want lexical search should not pay for a model they never load.
- Some users run offline, in CI or on locked-down machines, and cannot download at first use.

## Decision

- The model is not part of the `Ferret` package. It downloads on first semantic use into `models/<model-id>/` under the cache directory, with pinned SHA-256 checksums verified. Lexical search never loads ONNX Runtime or the model.
- `FERRET_MODEL_URL` / `FerretOptions.ModelUrl` point the download at a mirror (checksums still apply). `FERRET_MODEL_DIR` / `ModelDir` use a model already on disk. `FERRET_OFFLINE=1` / `Offline` turn a missing model into an error that names the directory. `ferret --model download` / `EnsureModel` fetch ahead of time. `IsModelAvailable` lets a host decide when to download.
- The CLI always includes the semantic code and ships as two GitHub release archives per platform:
  - `ferret-<rid>`: downloads the model on first use.
  - `ferret-bundled-<rid>` (built with `-p:BundleModel=true`): embeds the model and works offline.
- Each archive holds the exe and the ONNX Runtime library it loads from beside itself.
- `Ferret.Core` and `Ferret.Semantic` are internal projects bundled into the one `Ferret` package. `Ferret.Core` never depends on `Ferret.Semantic`; hybrid search is wired at the edge.

## Alternatives

- **Embed the model always (the PoC).** Simplest and offline by default, but every consumer carries 34 MB. Kept only as the opt-in bundled build.
- **Separate `Ferret.Semantic` package.** The cleanest way to keep lexical users light. Deferred: today the `Ferret` package still carries ONNX Runtime even if unused. A lexical-only package remains a possible later split.
- **Download only, no bundled build.** Fails offline and locked-down users.

## Consequences

- First `--sem` use needs the network unless the bundled build, a mirror or a local model dir is used. Failure modes are explicit (offline error, checksum mismatch).
- Two release artefacts per platform to build, test and document.
- Library users who never use semantic search still ship the ONNX Runtime assemblies with `Ferret`.
- The model files have a known name and layout (`model_quantized.onnx`, `vocab.txt`), which is what makes "bring your own model dir" work. It is not a general model-selection feature.
- Docs disagree: `docs/ARCHITECTURE.md` says in its principles that semantic search is a separate package, while its packages table and `docs/PROJECT.md` say it is bundled. This record follows the packages table and the code.
