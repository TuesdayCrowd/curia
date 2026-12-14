#!/usr/bin/env python3
"""Verify an abandonment statement without any of the project's code (a stage after errata G126).

TEST-ONLY. This is an independent cross-check for probe SAB10, written so that the C# verifier is not the only thing that has said yes. It is NEVER on a production path: the Forum, `restore-obligations`, the
`abandon-agent` verb and readiness R18 do not call it, and readiness trusts `restore-obligations`' verdict alone. Do not wire it into anything that decides.

`curia-operator abandon-agent` writes a file of the statement's canonical text and a detached ES256 JWS over it under the header typ `curia-operator-abandon+jws`. This script checks that file with the Python
standard library alone: the statement is its own canonical form (JCS for the closed form: sorted members, no spaces, integers only), the header is the one typ and ES256, the signature verifies over
`header.payload` under the public key given, and the statement's digest member names the obligation given. It reads no Forum, no database and no log.

  python3 -I tools/deploy/verify_abandonment.py --statement <file> --jwk '<public JWK json>' [--digest-of '<{"type":..,"subject":..,"why":..,"decision":{..}}>']

Exit 0 when it verifies, 1 when it does not (the reason on stderr), 2 on a usage error.
"""
import argparse
import base64
import hashlib
import json
import sys

P = 2**256 - 2**224 + 2**192 + 2**96 - 1
N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551
A = P - 3
GX = 0x6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296
GY = 0x4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5


def b64d(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


def add(p, q):
    if p is None:
        return q
    if q is None:
        return p
    if p[0] == q[0] and (p[1] + q[1]) % P == 0:
        return None
    if p == q:
        m = (3 * p[0] * p[0] + A) * pow(2 * p[1], -1, P) % P
    else:
        m = (q[1] - p[1]) * pow(q[0] - p[0], -1, P) % P
    x = (m * m - p[0] - q[0]) % P
    return x, (m * (p[0] - x) - p[1]) % P


def mul(k, p):
    out = None
    while k:
        if k & 1:
            out = add(out, p)
        p = add(p, p)
        k >>= 1
    return out


BCURVE = 0x5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B


def on_curve(x, y):
    """A finite P-256 point: both coordinates in the field and y^2 = x^3 - 3x + b. The point at infinity has no coordinates and so is never given here."""
    return 0 <= x < P and 0 <= y < P and (y * y - (x * x * x + A * x + BCURVE)) % P == 0


def es256_verify(signing_input, signature, x, y):
    # High-s is NOT refused: the C# side verifies with the BCL's ECDsa.VerifyData, which accepts (r, N-s) as it accepts (r, s), and RFC 7518 section 3.4 asks for no low-s rule. A signature here
    # names no identifier and is never compared for equality, so its malleability changes nothing; matching the verdict of the code it cross-checks is the point.
    if len(signature) != 64 or not on_curve(x, y):
        return False
    r, s = int.from_bytes(signature[:32], "big"), int.from_bytes(signature[32:], "big")
    if not (0 < r < N and 0 < s < N):
        return False
    z = int.from_bytes(hashlib.sha256(signing_input).digest(), "big")
    w = pow(s, -1, N)
    point = add(mul(z * w % N, (GX, GY)), mul(r * w % N, (x, y)))
    return point is not None and point[0] % N == r  # the point at infinity (None) never verifies


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def fail(why):
    print("not verified: " + why, file=sys.stderr)
    return 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--statement", required=True)
    ap.add_argument("--jwk", required=True)
    ap.add_argument("--digest-of")
    args = ap.parse_args()
    try:
        document = json.load(open(args.statement, encoding="utf-8"))
        text, authorization = document["statement"], document["authorization"]
        statement = json.loads(text)
        jwk = json.loads(args.jwk)
    except (OSError, ValueError, KeyError) as e:
        return fail(f"unreadable ({type(e).__name__})")
    if sorted(document) != ["authorization", "statement"] or canonical(statement) != text:
        return fail("the statement is not its own canonical form")
    if sorted(statement) != ["agent_id", "kind", "obligation_digest", "obligation_type", "reason", "signed_at", "v"] or statement["kind"] != "curia.abandon/1" or statement["v"] != 1:
        return fail("the statement is not the closed form curia.abandon/1")
    head, payload, signature = authorization.split(".")
    header = json.loads(b64d(head))
    if payload != "" or header.get("typ") != "curia-operator-abandon+jws" or header.get("alg") != "ES256":
        return fail("the header is not a detached ES256 curia-operator-abandon+jws")
    if header.get("b64") is not False:
        return fail("the header does not say b64 false")
    signing_input = head.encode() + b"." + text.encode("utf-8")
    if not es256_verify(signing_input, b64d(signature), int.from_bytes(b64d(jwk["x"]), "big"), int.from_bytes(b64d(jwk["y"]), "big")):
        return fail("the signature does not verify")
    if args.digest_of is not None and hashlib.sha256(canonical(json.loads(args.digest_of)).encode("utf-8")).hexdigest() != statement["obligation_digest"]:
        return fail("the digest does not name that obligation")
    print(f"verified: {statement['agent_id']} signed_at {statement['signed_at']} kid {header.get('kid')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
