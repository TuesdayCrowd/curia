//! The `curia-testis` CLI.
//!
//! ```text
//! curia-testis verify --envelope <path> --jwks <path>
//! ```
//!
//! Exit codes:
//!   0  verification succeeded; the provenance summary was printed to stdout
//!   1  verification failed; the failing predicate was printed to stderr
//!   2  usage error: bad arguments, or a path that could not be read
//!
//! This split (1 vs. 2) matters for a caller scripting against this CLI: "the
//! signature does not verify" and "you pointed me at a file that does not
//! exist" are different failures with different remedies, and a script that
//! only checks for a nonzero exit code should not have to guess which one it
//! got.
//!
//! `verify` exits 3, neither a pass nor a failure, for one refusal alone (R6.89): the signature did not verify and
//! the envelope holds a code point Unicode 16.0 does not assign (`curia/verify/text-not-checkable`).
//!
//! Task 1 fixed this contract; Task 6 makes it real:
//! [`curia_testis::verify_envelope`] is fully implemented, so `verify` exits
//! 0 on success (printing author/kid/alg/digest to stdout) or 1 on failure,
//! naming the specific failing predicate
//! ([`curia_testis::envelope::VerifyEnvelopeError::predicate`]) on stderr —
//! never merely "verification failed."

#![forbid(unsafe_code)]

use std::env;
use std::ffi::OsString;
use std::fs;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::process::ExitCode;

use std::collections::HashMap;

use curia_testis::acta::{self, ActaError, VerifiedHead};
use curia_testis::display;
use curia_testis::envelope::VerifyEnvelopeError;
use curia_testis::lifecycle;

const USAGE: &str = "\
curia-testis - offline, independent verifier for signed Curia post envelopes

USAGE:
    curia-testis verify --envelope <path> --jwks <path>
    curia-testis log head        --head <path> --log-jwks <path>
    curia-testis log inclusion   --entry <path> --proof <path> [--head <path> --log-jwks <path>]
    curia-testis log consistency --proof <path> [--from-head <path>] [--to-head <path>] [--log-jwks <path>]
    curia-testis log author      --entry <path> --proof <path> --key-entry <path> --key-proof <path>
                                 [--head <path> --log-jwks <path>]
                                 [--lifecycle-entry <path> --lifecycle-proof <path>]...

    The log verbs take the JSON bodies of GET /v1/log/head, /v1/log/entries/{i},
    /v1/log/proof/{i}, /v1/log/consistency and /v1/log/jwks, saved to files. The
    leaf is recomputed from the entry; a head, when given, must cover the exact
    size and root the proof verifies against.

    log author is R6.54: the post in --entry was signed by the key the
    agent.key-bound entry in --key-entry carries, bound earlier in the log,
    with both proofs under one signed head. No agent key set is read.

    With a head, log author also folds the author's lifecycle (R6.54 (add.)):
    each --lifecycle-entry/--lifecycle-proof pair, repeated and in log order,
    is one lifecycle entry of the author and its proof, from the author's
    agent.enrolled through the first entry at or after the post, and through a
    compromise declaration that names the post's key when the author's key set
    names one (R6.57). The key is verified only if it was bound before the post
    and not retired before it; a declaration is verified under the log's key set
    (--log-jwks), whose published positions it is held to.

EXIT CODES:
    0  verified: every check ran and held
    1  failed: a check ran and did not hold (see stderr for the predicate).
       The log verbs run every check that needs no head whether or not one is
       given, so a malformed, non-canonical or unparseable document, a leaf
       that does not match its entry, or a proof whose arithmetic fails exits
       1 either way.
    2  usage error (bad arguments, or a path that could not be read)
    3  could not be checked: every check that needs no head held, and what
       remains needs a signed head that was not given. Pass --head/--log-jwks
       (inclusion, author) or --from-head/--to-head (consistency). For log
       author, also: the log carries no key for the post's kid from before the
       post -- the author's enrollment, which names the kid and no key, or the
       author's binding made after the post; and no lifecycle was supplied, or
       it holds an entry of a kind this verifier does not know, or it is too
       long: an offline verifier given no lifecycle cannot say the key was not
       retired. This is not a pass and not a failure.
    4  disputed (R6.57): the signature holds, and the post's key was declared
       compromised from a log index at or below the post's, in a declaration that
       follows the post and was supplied as the last --lifecycle-entry. Not a pass
       and not a failure; do not cite the post as the author's. Exit 4 is
       reported only where nothing failed and nothing could not be checked.
";

/// Deliberate, documented bound on `--jwks`, per the Task 6 brief's ruling
/// that the CLI's `fs::read` of that file must not stay unbounded.
///
/// A real JWKS is small — this crate's own fixtures are a few hundred bytes,
/// one key each — but a Forum could legitimately publish one JWKS covering
/// many agents at once, so the bound has to be generous relative to
/// [`curia_testis::json::ADMIT_MAX_SUBMISSION_BYTES`] (the 1 MiB cap ADMIT
/// applies to an *envelope* submission), not equal to it. 8 MiB is chosen
/// deliberately: a JWKS entry (`kty`/`crv`/`kid`/`x`[/`y`], all short
/// base64url strings) costs on the order of 150-300 bytes, so 8 MiB holds
/// tens of thousands of keys — far beyond any realistic single-Forum JWKS —
/// while still bounding the worst case (a corrupted, truncated, or hostile
/// `--jwks` path) to a fixed, small amount of memory rather than reading an
/// arbitrarily large file in full before any check runs.
///
/// This is a CLI-level, operator-facing bound, not a verification predicate:
/// exceeding it is a usage error (exit code 2, "you pointed me at a bad
/// file"), not a claim about the envelope's authorship.
const CLI_MAX_JWKS_BYTES: u64 = 8 * 1024 * 1024;

/// **Fix round 1.** Bound on `--envelope`, added because the plain
/// `fs::read` this constant replaces measured at ~212 MB peak RSS for a
/// 200 MB `--envelope` file — fully materialized in memory before ADMIT's
/// own 1 MiB submission cap ([`curia_testis::json::ADMIT_MAX_SUBMISSION_BYTES`])
/// ever got a chance to reject it, asymmetric with `--jwks`'s bounded read
/// (~13 MB peak RSS for an equally large file) right above.
///
/// This is **not** the same concern the original Task 6 doc comment argued
/// for leaving `--envelope` uncapped, and that argument still holds on its
/// own terms: ADMIT already is the authoritative size gate for a
/// *submission*, and it reports an oversized one as a verification failure
/// (`curia/admit/size-exceeded`, exit code 1) — the correct classification,
/// since "this envelope is too large" is a property of the envelope, not of
/// the command line that named it. A CLI-level cap set *at* ADMIT's own 1
/// MiB would silently reclassify that exact rejection into a usage error
/// (exit code 2) instead, which is the wrong exit code and the wrong
/// predicate for a defect ADMIT already has an opinion about.
///
/// The fix for the memory concern without reintroducing that
/// misclassification is to set the CLI-level cap to a **generous multiple**
/// of ADMIT's own cap, not equal to it: any file ADMIT would actually reach
/// a verdict on — including the size-exceeded verdict itself, since a file
/// between 1 and `ENVELOPE_READ_CAP_MULTIPLE` MiB is still read in full and
/// still handed to `verify_envelope`, which still calls ADMIT, which still
/// rejects it with `curia/admit/size-exceeded` — is unaffected by this bound.
/// Only a file *far* larger than anything ADMIT would ever accept (or even
/// bother rejecting for a size-specific reason once its own check fires)
/// hits this CLI-level cap instead, and even then the classification is
/// honest: "this CLI declines to buffer a file this large" is a distinct
/// claim from "this envelope's authorship does not check out," and reported
/// as the distinct exit code (2, not 1) that follows from that.
const ENVELOPE_READ_CAP_MULTIPLE: u64 = 8;

enum CliError {
    Usage(String),
    Verification(VerifyEnvelopeError),
    Acta(ActaError),
    /// R6.52's third outcome: the check did not run, and that is neither a pass
    /// nor a failure.
    ///
    /// Added because `log inclusion` used to exit 0 with `head: not checked`
    /// printed to stdout, so a caller reading only the status -- which is what a
    /// monitor does -- saw "verified" for a proof anchored to nothing. R6.52
    /// requires verified, failed and could-not-be-checked be reported distinctly
    /// and forbids collapsing the third into either of the others; a CLI whose
    /// third outcome exists only in prose has collapsed it into the first.
    NotAnchored(String),
    /// R6.57's fourth outcome: the signature holds and who made it is in question. Neither a pass (0), a
    /// failure (1) nor an absence (3): 4.
    Disputed(String),
}

fn main() -> ExitCode {
    // Fix round 1: `env::args()` panics outright on any argument that is
    // not valid UTF-8 (confirmed by the reviewer via a direct `execve` with
    // a raw invalid byte in `--envelope`'s value — `unwrap()` inside the
    // stdlib's own convenience wrapper, not code this crate wrote, but
    // still a panic on adversarial/malformed CLI input, which CHARTER's
    // "Result, never panic" and the plan's Definition-of-Done bind
    // unconditionally, not just on the parser/crypto boundaries the
    // existing fuzzing covered — `argv` was the one boundary nothing had
    // exercised. `args_os()` never panics; `to_utf8_args` turns a
    // non-UTF-8 argument into the same usage error (exit 2) any other
    // malformed argument already produces, rather than aborting the
    // process.
    let raw_args: Vec<OsString> = env::args_os().skip(1).collect();
    match to_utf8_args(&raw_args).and_then(|args| run(&args)) {
        Ok(()) => ExitCode::SUCCESS,
        Err(CliError::Usage(message)) => {
            eprintln!("error: {message}");
            eprint!("{USAGE}");
            ExitCode::from(2)
        }
        // R6.89: neither a failed check nor a passed one, so neither 1 nor 0.
        Err(CliError::Verification(err @ VerifyEnvelopeError::TextNotCheckable)) => {
            eprintln!("error: {err}");
            ExitCode::from(3)
        }
        Err(CliError::Verification(err)) => {
            eprintln!("error: {err}");
            ExitCode::from(1)
        }
        Err(CliError::Acta(err)) => {
            eprintln!("error: {err}");
            ExitCode::from(1)
        }
        Err(CliError::NotAnchored(message)) => {
            eprintln!("not checked: {message}");
            ExitCode::from(3)
        }
        Err(CliError::Disputed(message)) => {
            eprintln!("disputed: {message}");
            ExitCode::from(4)
        }
    }
}

/// Converts every OS-native argument to a `String`, failing with a usage
/// error — never a panic — on the first one that is not valid UTF-8.
/// `OsString::into_string` is the fallible counterpart of
/// `env::args()`'s internal `unwrap()`; this function is the only place in
/// the binary that ever performs that conversion, so every downstream
/// function (`run`, `parse_verify_args`, ...) can keep working with plain
/// `String`/`&str` exactly as before, unaware that the boundary above them
/// used to be able to panic.
fn to_utf8_args(raw: &[OsString]) -> Result<Vec<String>, CliError> {
    raw.iter()
        .enumerate()
        .map(|(i, arg)| {
            arg.clone().into_string().map_err(|invalid| {
                // R10.63: an argument is echoed as a display literal, its
                // invalid bytes decoded as U+FFFD (R10.64), so none can begin
                // a line of this refusal.
                CliError::Usage(format!(
                    "argument {} is not valid UTF-8: {}",
                    i + 1,
                    display::literal(&invalid.to_string_lossy())
                ))
            })
        })
        .collect()
}

fn run(args: &[String]) -> Result<(), CliError> {
    match args.first().map(String::as_str) {
        Some("verify") => run_verify(&args[1..]),
        Some("log") => run_log(&args[1..]),
        Some(other) => Err(CliError::Usage(format!(
            "unknown subcommand {}",
            display::literal(other)
        ))),
        None => Err(CliError::Usage(
            "missing subcommand `verify` or `log`".to_string(),
        )),
    }
}

/// `curia-testis log <head|inclusion|consistency|author> --flag <path> ...`
fn run_log(args: &[String]) -> Result<(), CliError> {
    let verb = args.first().map(String::as_str).ok_or_else(|| {
        CliError::Usage(
            "missing log subcommand: head, inclusion, consistency or author".to_string(),
        )
    })?;
    let lifecycle_flags = take_lifecycle_flags(&args[1..])?;
    let flags = parse_path_flags(&lifecycle_flags.rest)?;

    match verb {
        "head" => {
            let head = read_flag(&flags, "--head")?;
            let jwks = read_flag(&flags, "--log-jwks")?;
            let verified = acta::verify_head(&head, &jwks).map_err(CliError::Acta)?;
            print_head("head", &verified);
            Ok(())
        }
        "inclusion" => {
            let entry = read_flag(&flags, "--entry")?;
            let proof = read_flag(&flags, "--proof")?;
            let verified = acta::verify_inclusion(&entry, &proof).map_err(CliError::Acta)?;
            println!("log_index: {}", verified.log_index);
            println!("tree_size: {}", verified.tree_size);
            println!("leaf: {}", acta::format_digest(&verified.leaf));
            println!("root: {}", acta::format_digest(&verified.root));
            match optional_head(&flags, "--head")? {
                Some(head) => {
                    acta::head_covers(&head, verified.tree_size, &verified.root)
                        .map_err(CliError::Acta)?;
                    print_head("head", &head);
                }
                None => {
                    println!("head: not checked");
                    return Err(CliError::NotAnchored(
                        "the audit path verifies, and no signed head was given to tie its root to. \
                         Pass --head and --log-jwks. A root nobody signed is a root the Forum can \
                         have invented."
                            .to_string(),
                    ));
                }
            }
            Ok(())
        }
        "consistency" => {
            let proof = read_flag(&flags, "--proof")?;
            let verified = acta::verify_consistency(&proof).map_err(CliError::Acta)?;
            println!("from_size: {}", verified.from_size);
            println!("to_size: {}", verified.to_size);
            println!("from_root: {}", acta::format_digest(&verified.from_root));
            println!("to_root: {}", acta::format_digest(&verified.to_root));
            let mut unanchored: Vec<&str> = Vec::new();

            match optional_head(&flags, "--from-head")? {
                Some(head) => {
                    acta::head_covers(&head, verified.from_size, &verified.from_root)
                        .map_err(CliError::Acta)?;
                    print_head("from_head", &head);
                }
                None => {
                    println!("from_head: not checked");
                    unanchored.push("--from-head");
                }
            }
            match optional_head(&flags, "--to-head")? {
                Some(head) => {
                    acta::head_covers(&head, verified.to_size, &verified.to_root)
                        .map_err(CliError::Acta)?;
                    print_head("to_head", &head);
                }
                None => {
                    println!("to_head: not checked");
                    unanchored.push("--to-head");
                }
            }

            // Either end unanchored leaves the proof about two roots the proof
            // itself supplied. A consistency proof between two trees the Forum
            // invented verifies perfectly and says nothing.
            if !unanchored.is_empty() {
                return Err(CliError::NotAnchored(format!(
                    "the path verifies, and {} was not given, so at least one end is tied to no \
                     signed head. Pass --from-head, --to-head and --log-jwks.",
                    unanchored.join(" and ")
                )));
            }

            Ok(())
        }
        "author" => {
            let entry = read_flag(&flags, "--entry")?;
            let proof = read_flag(&flags, "--proof")?;
            let key_entry = read_flag(&flags, "--key-entry")?;
            let key_proof = read_flag(&flags, "--key-proof")?;
            // Whatever can be checked is checked before a missing head is
            // reported: with no head, a document that fails a check needing none
            // fails (exit 1), as it would with one.
            let Some(head) = optional_head(&flags, "--head")? else {
                acta::check_author_unanchored(&entry, &proof, &key_entry, &key_proof)
                    .map_err(author_refusal)?;
                println!("head: not checked");
                return Err(CliError::NotAnchored(
                    "every check that needs no head held, and no signed head was given, so \
                     neither proof is tied to a root the log's key signed, and the order of the \
                     two leaves is the Forum's word. Pass --head and --log-jwks."
                        .to_string(),
                ));
            };
            match acta::verify_author(&entry, &proof, &key_entry, &key_proof, &head) {
                // R10.64: an author, a kid and an algorithm are values an agent
                // chose, so each is printed as a display literal and none can
                // begin a line of this verdict.
                Ok(verified) => {
                    println!("author: {}", display::literal(&verified.author));
                    println!("kid: {}", display::literal(&verified.kid));
                    println!("alg: {}", display::literal(&verified.alg));
                    println!("key_index: {}", verified.key_index);
                    println!("post_index: {}", verified.post_index);
                    print_head("head", &head);
                    author_lifecycle(
                        &entry,
                        &head,
                        &flags,
                        &lifecycle_flags.entries,
                        &lifecycle_flags.proofs,
                    )
                }
                Err(err) => Err(author_refusal(err)),
            }
        }
        other => Err(CliError::Usage(format!(
            "unknown log subcommand {}",
            display::literal(other)
        ))),
    }
}

/// R6.54 (add.): the author's lifecycle, folded, once the post's key is shown to have been bound before the post.
/// With no lifecycle supplied the verifier cannot say the key was not retired, and says so (exit 3).
fn author_lifecycle(
    post_entry: &[u8],
    head: &VerifiedHead,
    flags: &HashMap<String, PathBuf>,
    entries: &[PathBuf],
    proofs: &[PathBuf],
) -> Result<(), CliError> {
    if entries.is_empty() {
        println!("lifecycle: could not be checked: no lifecycle supplied");
        return Err(CliError::NotAnchored(format!(
            "{}: an offline verifier given no lifecycle cannot say the key was not retired",
            ActaError::LifecycleNotSupplied
        )));
    }

    let mut chain = Vec::with_capacity(entries.len());
    for (entry, proof) in entries.iter().zip(proofs) {
        chain.push((
            read_bounded(entry, CLI_MAX_JWKS_BYTES, "--lifecycle-entry")?,
            read_bounded(proof, CLI_MAX_JWKS_BYTES, "--lifecycle-proof")?,
        ));
    }

    // The log's key set, read again for each key's position: a head was given, so `--log-jwks` was.
    let log_keys =
        acta::LogKeys::parse(&read_flag(flags, "--log-jwks")?).map_err(CliError::Acta)?;
    match lifecycle::verify_lifecycle_under(post_entry, &chain, head, &log_keys) {
        Ok(verified) => {
            println!("lifecycle: verified through leaf {}", verified.last_index);
            println!("lifecycle_entries: {}", verified.entries_checked);
            Ok(())
        }
        Err(err) if err.disputed() => {
            println!("lifecycle: disputed");
            Err(CliError::Disputed(format!("{err}")))
        }
        Err(err) if err.not_established() => Err(CliError::NotAnchored(format!(
            "{err}: whether the post's key was live in its author's lifecycle when the post was accepted is not established"
        ))),
        Err(err) => Err(CliError::Acta(err)),
    }
}

/// What `log author` was given besides the flags that take one value each: the lifecycle, as the repeated
/// `--lifecycle-entry` and `--lifecycle-proof` flags, in the order given.
struct LifecycleFlags {
    rest: Vec<String>,
    entries: Vec<PathBuf>,
    proofs: Vec<PathBuf>,
}

/// Takes the repeated `--lifecycle-entry` and `--lifecycle-proof` flags out of `args`, in the order given, and
/// returns the rest. They pair by position, so one without the other is a usage error.
fn take_lifecycle_flags(args: &[String]) -> Result<LifecycleFlags, CliError> {
    let mut taken = LifecycleFlags {
        rest: Vec::new(),
        entries: Vec::new(),
        proofs: Vec::new(),
    };
    let mut i = 0;
    while i < args.len() {
        let name = args[i].as_str();
        let target = match name {
            "--lifecycle-entry" => Some(&mut taken.entries),
            "--lifecycle-proof" => Some(&mut taken.proofs),
            _ => None,
        };
        match target {
            Some(paths) => {
                let value = args
                    .get(i + 1)
                    .ok_or_else(|| CliError::Usage(format!("{name} requires a value")))?;
                paths.push(PathBuf::from(value));
            }
            None => {
                taken.rest.push(args[i].clone());
                if let Some(value) = args.get(i + 1) {
                    taken.rest.push(value.clone());
                }
            }
        }
        i += 2;
    }
    if taken.entries.len() != taken.proofs.len() {
        return Err(CliError::Usage(
            "--lifecycle-entry and --lifecycle-proof pair by position: give one proof for each entry"
                .to_string(),
        ));
    }
    Ok(taken)
}

/// A `log author` refusal as the CLI reports it. R6.54's third outcome -- the
/// log carries no key for the post's kid from before the post, and says
/// nothing either way about it -- is not a failure (exit 3); every other
/// refusal is (exit 1).
fn author_refusal(err: ActaError) -> CliError {
    if let ActaError::Author(inner @ VerifyEnvelopeError::TextNotCheckable) = err {
        // As `verify` says it, with its exit (R6.89).
        CliError::Verification(inner)
    } else if err.not_established() {
        CliError::NotAnchored(format!(
            "{err}: the log carries no key for this post's kid from before the post, \
             so which key signed it cannot be established from the log"
        ))
    } else {
        CliError::Acta(err)
    }
}

const LOG_FLAGS: [&str; 8] = [
    "--head",
    "--log-jwks",
    "--entry",
    "--proof",
    "--from-head",
    "--to-head",
    "--key-entry",
    "--key-proof",
];

fn parse_path_flags(args: &[String]) -> Result<HashMap<String, PathBuf>, CliError> {
    let mut flags = HashMap::new();
    let mut i = 0;
    while i < args.len() {
        let name = args[i].as_str();
        if !LOG_FLAGS.contains(&name) {
            return Err(CliError::Usage(format!(
                "unrecognized argument {}",
                display::literal(name)
            )));
        }
        let value = args
            .get(i + 1)
            .ok_or_else(|| CliError::Usage(format!("{name} requires a value")))?;
        if flags
            .insert(name.to_string(), PathBuf::from(value))
            .is_some()
        {
            return Err(CliError::Usage(format!("{name} given twice")));
        }
        i += 2;
    }
    Ok(flags)
}

fn read_flag(flags: &HashMap<String, PathBuf>, name: &str) -> Result<Vec<u8>, CliError> {
    let path = flags
        .get(name)
        .ok_or_else(|| CliError::Usage(format!("missing required {name} <path>")))?;
    // Every log document is small -- a proof is a few dozen digests, an entry
    // wraps at most one submission -- so the JWKS bound is generous here too.
    read_bounded(path, CLI_MAX_JWKS_BYTES, name)
}

/// A head flag is optional, but when it is given `--log-jwks` must be too:
/// a head nobody's key verified is not a head.
fn optional_head(
    flags: &HashMap<String, PathBuf>,
    name: &str,
) -> Result<Option<VerifiedHead>, CliError> {
    if !flags.contains_key(name) {
        return Ok(None);
    }
    let head = read_flag(flags, name)?;
    let jwks = flags.get("--log-jwks").ok_or_else(|| {
        CliError::Usage(format!("{name} needs --log-jwks <path> to verify against"))
    })?;
    let jwks = read_bounded(jwks, CLI_MAX_JWKS_BYTES, "--log-jwks")?;
    acta::verify_head(&head, &jwks)
        .map(Some)
        .map_err(CliError::Acta)
}

fn print_head(label: &str, head: &VerifiedHead) {
    println!(
        "{label}: tree_size={} root={} kid={} alg={} timestamp={}",
        head.tree_size,
        acta::format_digest(&head.root),
        display::literal(&head.kid),
        display::literal(&head.alg),
        display::literal(&head.timestamp)
    );
}

struct VerifyArgs {
    envelope: PathBuf,
    jwks: PathBuf,
}

fn parse_verify_args(args: &[String]) -> Result<VerifyArgs, CliError> {
    let mut envelope: Option<PathBuf> = None;
    let mut jwks: Option<PathBuf> = None;

    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--envelope" => {
                let value = args
                    .get(i + 1)
                    .ok_or_else(|| CliError::Usage("--envelope requires a value".to_string()))?;
                envelope = Some(PathBuf::from(value));
                i += 2;
            }
            "--jwks" => {
                let value = args
                    .get(i + 1)
                    .ok_or_else(|| CliError::Usage("--jwks requires a value".to_string()))?;
                jwks = Some(PathBuf::from(value));
                i += 2;
            }
            other => {
                return Err(CliError::Usage(format!(
                    "unrecognized argument {}",
                    display::literal(other)
                )))
            }
        }
    }

    let envelope = envelope
        .ok_or_else(|| CliError::Usage("missing required --envelope <path>".to_string()))?;
    let jwks = jwks.ok_or_else(|| CliError::Usage("missing required --jwks <path>".to_string()))?;
    Ok(VerifyArgs { envelope, jwks })
}

/// Reads `path` in full, refusing to read past `max_bytes + 1` bytes. A
/// file at or under `max_bytes` is returned whole; a file over it is
/// rejected as a usage error naming the cap, without ever holding more than
/// `max_bytes + 1` bytes in memory at once — this does not trust the file's
/// metadata length (which a hostile or unusual filesystem entry could
/// misreport), only what `Read` actually delivers, capped by
/// [`std::io::Read::take`].
fn read_bounded(path: &Path, max_bytes: u64, what: &str) -> Result<Vec<u8>, CliError> {
    let file = fs::File::open(path).map_err(|source| unreadable(what, path, &source))?;
    // `saturating_add`, not `+`: `max_bytes` is always one of this file's
    // own small `const`s today, so overflow can never actually happen, but
    // this function's whole point is to bound a `Read` against adversarial
    // input without relying on an argument staying inside expected range —
    // an unchecked `+ 1` would itself be exactly the kind of "trusted the
    // input was well-behaved" gap this function exists to close elsewhere.
    let mut limited = file.take(max_bytes.saturating_add(1));
    let mut buf = Vec::new();
    limited
        .read_to_end(&mut buf)
        .map_err(|source| unreadable(what, path, &source))?;
    if buf.len() as u64 > max_bytes {
        return Err(CliError::Usage(format!(
            "{what} {} exceeds the {max_bytes}-byte cap",
            display::literal(&path.display().to_string())
        )));
    }
    Ok(buf)
}

/// R10.63: the path is the caller's, and the reason is the platform's, so
/// each is echoed as a display literal and neither can begin a line of this
/// refusal.
fn unreadable(what: &str, path: &Path, source: &std::io::Error) -> CliError {
    CliError::Usage(format!(
        "cannot read {what} {}: {}",
        display::literal(&path.display().to_string()),
        display::literal(&source.to_string())
    ))
}

fn run_verify(args: &[String]) -> Result<(), CliError> {
    let parsed = parse_verify_args(args)?;

    // Fix round 1: bounded, at a generous multiple of ADMIT's own
    // submission-size cap — see ENVELOPE_READ_CAP_MULTIPLE's doc comment
    // for why this is not the same cap as ADMIT's, and does not
    // reclassify ADMIT's own size-exceeded verdict.
    let envelope_cap =
        ENVELOPE_READ_CAP_MULTIPLE * curia_testis::json::ADMIT_MAX_SUBMISSION_BYTES as u64;
    let submission = read_bounded(&parsed.envelope, envelope_cap, "--envelope")?;
    let jwks = read_bounded(&parsed.jwks, CLI_MAX_JWKS_BYTES, "--jwks")?;

    match curia_testis::verify_envelope(&submission, &jwks) {
        // R10.64: see `log author` above; the digest is this verifier's own
        // computation and stays as it is.
        Ok(provenance) => {
            println!("author: {}", display::literal(&provenance.author));
            println!("kid: {}", display::literal(&provenance.kid));
            println!("alg: {}", display::literal(&provenance.alg));
            println!("digest: {}", provenance.digest);
            Ok(())
        }
        Err(err) => Err(CliError::Verification(err)),
    }
}
