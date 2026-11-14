# 0003. Plain mode is ripgrep-compatible; ranked modes are explicit additions

- Status: Accepted (recorded post hoc, 2026-11-07)

## Context

Ferret exists to rank results, but people and agents already type `rg pattern`. The CLI must not break that muscle memory, and scripts that call `rg` should be able to call `ferret` instead. Ranked search is different in kind: it takes terms rather than a regex, orders by relevance, and bounds its output.

## Decision

- `ferret <pattern> [path...]` is plain grep. Core flags, output format, exit codes (0 on a match, 1 on none) and ignore handling (`.gitignore`, `.ignore`, plus the additive `.ferretignore`) follow `rg`. Flags that exist in `rg` keep `rg`'s meaning.
- Ranking is opt-in through mode flags: `--lex`, `--sem`, `--hybrid`. They are mutually exclusive. In a ranked mode the argument is terms, not a regex, and `--help` says so.
- Ferret-only flags (`--limit`, `--scores`, `--jsonl`, `--no-snippet`, `--snippet-length`) use names `rg` does not. They are a usage error outside a ranked mode, so plain mode stays `rg`-pure. `--limit` never reuses `-m/--max-count`.
- The mode flags have no short forms, because `-l` is `rg`'s `--files-with-matches`.
- The compat corpus (`tests/corpus/compat`) is generated from real `rg` output and run in CI. Expected output comes from `rg`, not from Ferret's own judgement.

## Where Ferret differs from rg (known gaps)

Recorded as `gap` files in the compat corpus. A gap case must still differ from `rg`; delete the `gap` file when it is fixed.

- `rg` keeps the trailing `\r` on CRLF lines; Ferret's line reader strips it.
- `rg` transcodes UTF-16 files with a BOM; Ferret sees the NUL bytes and skips the file as binary.

Ranked modes differ by design: term matching instead of regex, ordering by score, bounded output, and a default `--limit` of 100.

## Alternatives

- **A `ferret search` subcommand for ranked search.** The first design note recommended it, since ranked search does not fit `rg`'s contract. Mode flags won in the CLI: with no subcommands there is nothing to shadow a pattern, so `ferret search` stays searchable as a literal. The cost is that mode rules (exclusivity, flag gating) live in argument validation.
- **Rank by default.** Breaks drop-in behaviour and surprises scripts.
- **A looser, "inspired by rg" CLI.** Cheaper to build, but loses the main reason to adopt it.

## Consequences

- Any change to plain mode is checked against `rg` output. New divergences must be recorded as gaps, not silently accepted.
- Argu has no `--` marker, no clustered short flags and passes unknown flags through as positionals. `Args.fs` handles these by hand to stay `rg`-like.
- Behaviour tied to features `rg` has but Ferret does not is out of scope until it is added with its compat case.
