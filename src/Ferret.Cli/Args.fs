module Ferret.Cli.Args

open Argu

/// Flat, no subcommands: like `rg`, everything is a flag and the first positional is the pattern.
type FerretArgs =
    | [<MainCommand>] Positional of pattern_then_paths: string
    | [<AltCommandLine("-i")>] Ignore_Case
    | [<AltCommandLine("-F")>] Fixed_Strings
    | [<AltCommandLine("-n")>] Line_Number
    | [<AltCommandLine("-l")>] Files_With_Matches
    | [<AltCommandLine("-c")>] Count
    | [<AltCommandLine("-w")>] Word_Regexp
    | [<AltCommandLine("-V")>] Version
    | Index
    | Clean
    | Lex
    | Sem
    | Hybrid
    | Fuz
    | Prefix
    | Model of action: string
    | Limit of count: int
    | Scores
    | Jsonl
    | No_Index
    | Timings
    | Debug

    interface IArgParserTemplate with
        member this.Usage =
            match this with
            | Positional _ -> "pattern to search for, followed by the files or directories to search (default: current directory)."
            | Ignore_Case -> "case insensitive search."
            | Fixed_Strings -> "treat the pattern as a literal string, not a regex."
            | Line_Number -> "show line numbers."
            | Files_With_Matches -> "print only the paths of files with matches."
            | Count -> "print the number of matching lines per file."
            | Word_Regexp -> "only match whole words."
            | Version -> "print the version."
            | Index -> "build or update the persisted index without searching. With --sem, the semantic index; with --hybrid, both. With --clean, rebuild it from scratch."
            | Clean -> "delete the persisted indexes (lexical and semantic). With --index, rebuild it afterwards (with --hybrid, both)."
            | Lex -> "ranked lexical (BM25) search: the first positional is the query terms, not a regex."
            | Sem -> "ranked semantic (embedding) search: the first positional is the query. Downloads the model on first use and builds the index as needed."
            | Hybrid -> "ranked hybrid search: BM25 and semantic rankings fused with reciprocal rank fusion. The first positional is the query. Needs the semantic model and index; opt-in."
            | Fuz -> "ranked lexical search that tolerates typos: a query word found in no file stands for the indexed words within a few edits of it. The first positional is the query terms. Corrections are printed to stderr."
            | Prefix -> "with --fuz, also match indexed words that start with the last query word (at least 3 characters), for half-typed words."
            | Model _ -> "`download` fetches the semantic model into the cache so --sem can run offline. FERRET_MODEL_DIR points at an existing model."
            | Limit _ -> "with --lex, --sem, --hybrid or --fuz, the maximum number of files to return (default: 100)."
            | Scores -> "with --lex, --sem, --hybrid or --fuz, prefix each result line with its relevance score."
            | Jsonl -> "with --lex, --sem, --hybrid or --fuz, print one JSON object per result line (file, line, score, text; with --fuz also expansions)."
            | No_Index -> "with --lex or --fuz, ignore the persisted index and read every file."
            | Timings -> "with --lex, --sem, --hybrid or --fuz, print the time spent in each phase to stderr."
            | Debug -> "print stack traces for unexpected errors."

let private clusterable = set "inlcwF"

/// Expand clustered short flags (`-in` becomes `-i -n`) like `rg`. Argu does not do this itself.
let expandShortFlags (argv: string[]) : string[] =
    let rec go afterSeparator (args: string list) =
        match args with
        | [] -> []
        | "--" :: rest -> "--" :: go true rest
        | arg :: rest when
            not afterSeparator
            && arg.Length > 2
            && arg[0] = '-'
            && arg[1] <> '-'
            && arg.Substring 1 |> Seq.forall clusterable.Contains
            ->
            [ for c in arg.Substring 1 -> $"-{c}" ] @ go afterSeparator rest
        | arg :: rest -> arg :: go afterSeparator rest
    go false (List.ofArray argv) |> Array.ofList

/// Split argv at the first `--`: Argu has no end-of-options marker, so everything after it is
/// returned as literal positionals (pattern or paths) and never parsed as flags.
let splitSeparator (argv: string[]) : string[] * string list =
    match Array.tryFindIndex ((=) "--") argv with
    | Some i -> argv[.. i - 1], List.ofArray argv[i + 1 ..]
    | None -> argv, []

/// Argu hands unrecognised flags to the main command as positionals. rg rejects them, so we do too.
let tryFindUnrecognizedFlag (positionals: string list) : string option =
    positionals |> List.tryFind (fun p -> p.Length > 1 && p[0] = '-')
