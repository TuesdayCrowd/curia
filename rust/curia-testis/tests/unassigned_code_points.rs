//! Errata G164 (R6.88): the unassigned-code-point rule is for bytes being written. [`curia_testis::json::admit`]
//! applies it; nothing that verifies stored bytes does, so a document accepted before the rule keeps the verdict
//! it had. And Unicode 16.0's own `NormalizationTest.txt` through this crate's normalization.

use std::path::{Path, PathBuf};

use base64::Engine;
use curia_testis::envelope::{verify_envelope, VerifyEnvelopeError};
use curia_testis::json::{self, Value};
use ed25519_dalek::{Signer, SigningKey};

fn conformance() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../../conformance")
}

/// U+1ACF, unassigned in Unicode 16.0, built from its number.
fn unassigned() -> String {
    char::from_u32(0x1ACF).expect("a scalar value").to_string()
}

#[test]
fn admit_refuses_and_admit_stored_accepts_and_the_refusal_names_only_the_path() {
    for wire in [
        format!(r#"{{"envelope":{{"refs":["a","b{}"]}}}}"#, unassigned()),
        format!(r#"{{"envelope":{{"{}":1}}}}"#, unassigned()),
    ] {
        let refusal = json::admit(wire.as_bytes()).expect_err("unassigned");
        assert_eq!(refusal.predicate(), "curia/admit/unassigned-code-point");
        let said = refusal.to_string();
        assert!(said.contains("envelope"), "{said}");
        assert!(
            !said.contains(&unassigned()) && !said.to_lowercase().contains("1acf"),
            "{said}"
        );
        assert!(json::admit_stored(wire.as_bytes()).is_ok());
    }
}

/// The sentence R6.89 has `verify` say, after its predicate. The C# client holds its copy to the errata, and its
/// end-to-end probe holds that copy to this binary.
const NOT_CHECKABLE: &str = "curia/verify/text-not-checkable: the signature did not verify over this text as this verifier normalizes it, and the text holds a code point that Unicode 16.0 does not assign, whose normalization the canonicalization version does not fix; this is neither a failed check nor a passed one";

fn minimal(file: &str) -> Vec<u8> {
    std::fs::read(
        conformance()
            .join("envelope")
            .join("ed25519-minimal")
            .join(file),
    )
    .expect("the vector")
}

/// The minimal vector with `suffix` written into its body after the signature was made.
fn edited(suffix: &str) -> String {
    let submission = String::from_utf8(minimal("submission.json")).expect("UTF-8");
    let edited = submission.replace("Minimal fixture", &format!("Minimal{suffix} fixture"));
    assert_ne!(edited, submission);
    edited
}

fn refusal(submission: &str, jwks: &[u8]) -> VerifyEnvelopeError {
    verify_envelope(submission.as_bytes(), jwks).expect_err("refused")
}

#[test]
fn a_stored_post_holding_one_whose_signature_fails_could_not_be_checked() {
    let jwks = minimal("jwks.json");
    let member = String::from_utf8(minimal("submission.json"))
        .expect("UTF-8")
        .replace(
            r#""model_hint": null"#,
            &format!(r#""model_hint": null, "x{}": 1"#, unassigned()),
        );

    for submission in [edited(&unassigned()), member] {
        let error = refusal(&submission, &jwks);

        assert_eq!(error, VerifyEnvelopeError::TextNotCheckable);
        assert_eq!(error.to_string(), NOT_CHECKABLE);
        assert_eq!(error.predicate(), "curia/verify/text-not-checkable");
    }
}

#[test]
fn every_other_failure_of_such_a_post_and_a_failed_signature_over_assigned_text_stay_failed() {
    let jwks = minimal("jwks.json");
    let text = String::from_utf8(jwks.clone()).expect("UTF-8");
    let other_kid = text.replace("conformance-ed25519-minimal", "another-kid");
    let es256 =
        std::fs::read(conformance().join("envelope/es256-minimal/jwks.json")).expect("the key set");
    let wrong_alg = String::from_utf8(es256)
        .expect("UTF-8")
        .replace("conformance-es256-minimal", "conformance-ed25519-minimal");
    let post = edited(&unassigned());

    for (submission, keys, predicate) in [
        (&post, other_kid.as_bytes(), "curia/jws/key-not-found"),
        (
            &post,
            wrong_alg.as_bytes(),
            "curia/jws/key-algorithm-mismatch",
        ),
        (&edited("!"), jwks.as_slice(), "curia/jws/signature-invalid"),
    ] {
        assert_eq!(refusal(submission, keys).predicate(), predicate);
    }
}

/// A post accepted before the rule, signed over text that holds one: its signature still verifies. Signed here with
/// the published conformance key of `envelope/ed25519-minimal`, which this crate never does outside a test.
#[test]
fn a_stored_post_holding_one_whose_signature_verifies_still_verifies() {
    let submission = edited(&unassigned());
    let members: std::collections::BTreeMap<String, Box<serde_json::value::RawValue>> =
        serde_json::from_str(&submission).expect("the submission");
    let signature: String = serde_json::from_str(members["signature"].get()).expect("a string");
    let header = signature.split('.').next().expect("a header");

    let keys: serde_json::Value =
        serde_json::from_slice(&minimal("private-keys.json")).expect("the key file");
    let d = keys["keys"][0]["d"].as_str().expect("the private member");
    let base64url = base64::engine::general_purpose::URL_SAFE_NO_PAD;
    let seed: [u8; 32] = base64url
        .decode(d)
        .expect("base64url")
        .try_into()
        .expect("32 bytes");

    let mut input = format!("{header}.").into_bytes();
    input.extend(
        curia_testis::canonicalize_with_nfc(members["envelope"].get().as_bytes())
            .expect("canonicalizes"),
    );
    let signed = SigningKey::from_bytes(&seed).sign(&input);
    let resigned = submission.replace(
        &signature,
        &format!("{header}..{}", base64url.encode(signed.to_bytes())),
    );

    verify_envelope(resigned.as_bytes(), &minimal("jwks.json")).expect("verifies as it did");
}

/// The binary: exit 3, neither a pass nor a failure, and the sentence alone, with no value and no path.
#[test]
fn verify_exits_3_for_it_and_says_the_sentence() {
    let dir = Path::new(env!("CARGO_TARGET_TMPDIR")).join("text-not-checkable");
    std::fs::create_dir_all(&dir).expect("a directory");
    let envelope = dir.join("submission.json");
    std::fs::write(&envelope, edited(&unassigned())).expect("writes");
    let jwks = conformance().join("envelope/ed25519-minimal/jwks.json");

    let output = std::process::Command::new(env!("CARGO_BIN_EXE_curia-testis"))
        .arg("verify")
        .args(["--envelope".as_ref(), envelope.as_os_str()])
        .args(["--jwks".as_ref(), jwks.as_os_str()])
        .output()
        .expect("the binary runs");

    assert_eq!(output.status.code(), Some(3));
    assert_eq!(
        String::from_utf8(output.stderr).expect("UTF-8"),
        format!("error: {NOT_CHECKABLE}\n")
    );
    assert!(output.stdout.is_empty());
}

fn column(text: &str) -> String {
    text.split_whitespace()
        .map(|c| char::from_u32(u32::from_str_radix(c, 16).expect("hex")).expect("a scalar value"))
        .collect()
}

fn nfc(text: &str) -> String {
    let mut wire = String::from("\"");
    for c in text.chars() {
        let mut units = [0u16; 2];
        for unit in c.encode_utf16(&mut units) {
            wire.push_str(&format!("\\u{unit:04x}"));
        }
    }
    wire.push('"');
    let canonical =
        curia_testis::canonicalize_with_nfc(wire.as_bytes()).expect("a string normalizes");
    match json::parse(&canonical).expect("canonical bytes parse") {
        Value::String(s) => s,
        other => panic!("{other:?}"),
    }
}

#[test]
fn every_line_of_unicode_16_normalization_test_normalizes_as_it_says() {
    let file = std::fs::read_to_string(
        conformance()
            .join("ucd-16.0.0")
            .join("NormalizationTest.txt"),
    )
    .expect("the Unicode data file");
    let mut lines = 0;
    for line in file.lines() {
        let data = line.split('#').next().unwrap_or("").trim();
        if data.is_empty() || data.starts_with('@') {
            continue;
        }
        let c: Vec<String> = data.split(';').take(5).map(column).collect();
        lines += 1;
        // NUL is refused on every parse path (R6.40), written as an escape or not; the file holds none.
        assert_eq!(nfc(&c[0]), c[1], "{line}");
        assert_eq!(nfc(&c[1]), c[1], "{line}");
        assert_eq!(nfc(&c[2]), c[1], "{line}");
        assert_eq!(nfc(&c[3]), c[3], "{line}");
        assert_eq!(nfc(&c[4]), c[3], "{line}");
    }
    assert!(lines > 19_000, "{lines} lines");
}
