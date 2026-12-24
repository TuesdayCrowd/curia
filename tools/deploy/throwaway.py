#!/usr/bin/env python3
"""The throwaway world of the restore drill and the soak (errata G106, R11.134; plan 2026-12-05-the-restore-and-the-soak, ruling 12).

Stdlib only. Everything here refuses, BEFORE it runs psql, pg_dump or anything else, an admin URL whose host is not loopback or a unix socket and a database
or role name that does not carry the prefix curia_drill_ or curia_soak_. Pointing it at a hosted database is the owner's act and is refused by construction.
Databases and roles it created are dropped on exit, on a signal and by an explicit close, and the Forum processes it started are killed by PID.

    python3 -I tools/deploy/throwaway.py create --admin-url postgresql://localhost:5432/postgres [--kind drill|soak] [--skip 11 ...] [--upto N]
    python3 -I tools/deploy/throwaway.py drop   --admin-url postgresql://localhost:5432/postgres --name curia_drill_xxxx
"""
import argparse
import atexit
import glob
import json
import os
import random
import re
import secrets
import shlex
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

PREFIXES = ("curia_drill_", "curia_soak_")
NAME_RE = re.compile(r"^(curia_drill_|curia_soak_)[a-z0-9_]{1,40}$")
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
PASSWORD = "throwaway-pw"  # a password of a role that exists on a loopback database for the length of a run


class Refused(Exception):
    """A fence: nothing was run."""


def host_is_loopback(host):
    host = host.strip("[]")
    return host in ("localhost", "::1") or host.startswith("127.") or host.startswith("/")


def check_admin_url(url):
    """Refuse an admin URL whose host is not loopback or a unix socket. Called before any psql or pg_dump runs."""
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme not in ("postgresql", "postgres"):
        raise Refused(f"the admin URL is not a postgresql:// URL: refused before anything ran")
    hosts = []
    if parsed.hostname:
        hosts.append(parsed.hostname)
    query = urllib.parse.parse_qs(parsed.query)
    hosts.extend(query.get("host", []))
    hosts.extend(query.get("hostaddr", []))
    # What libpq adds from outside the URL: PGHOST where the URL names no host, PGHOSTADDR beside any host, and a service file, which this does not read and so refuses.
    if "service" in query or os.environ.get("PGSERVICE"):
        raise Refused("a connection service (service= or PGSERVICE) can name any host: unset it (refused before anything ran)")
    if not hosts:
        hosts.append(os.environ.get("PGHOST", ""))
    if "hostaddr" not in query:
        hosts.append(os.environ.get("PGHOSTADDR", ""))
    hosts = [h for h in hosts if h]
    for h in hosts:
        for part in h.split(","):
            if not host_is_loopback(part):
                raise Refused("the admin URL names a host that is not loopback or a unix socket: this tool never touches a hosted database (refused before anything ran)")
    return url


def check_name(name):
    if not NAME_RE.match(name or ""):
        raise Refused("a database or role name must start with curia_drill_ or curia_soak_ and hold only lower-case letters, digits and underscores (refused before anything ran)")
    return name


def url_for(admin_url, database, fenced=True):
    if fenced:
        check_admin_url(admin_url)
    parsed = urllib.parse.urlparse(admin_url)
    # Written out, not urlunparse'd: that drops the empty host of postgresql:///db and gives postgresql:/db.
    return f"{parsed.scheme}://{parsed.netloc}/{database}" + (f"?{parsed.query}" if parsed.query else "")


def npgsql_address(admin_url):
    """The (host, port) Npgsql reaches the admin URL's server at. A URL with no host is psql's local socket, which Npgsql takes as Host=<directory>: the URL's ?host=, else the server's own setting."""
    parsed = urllib.parse.urlparse(admin_url)
    query = urllib.parse.parse_qs(parsed.query)
    named = (query.get("hostaddr") or query.get("host") or [parsed.hostname])[0]
    if named:
        host = named.split(",")[0]
    else:
        # A login that may not read the setting, or a server with no socket, is left on TCP localhost.
        rc, out, _ = psql(admin_url, "postgres", "SHOW unix_socket_directories", fenced=False)
        first = out.split(",")[0].strip() if rc == 0 else ""
        host = first if first.startswith("/") else "localhost"
    return host, query.get("port", [parsed.port or 5432])[0]


def psql(admin_url, database, sql, stdin=None, timeout=600, fenced=True):
    """Run one psql after the fences (the backup drill reads a real source and passes fenced=False; it still fences every name it creates). Returns (returncode, stdout, stderr)."""
    url = url_for(admin_url, database, fenced)
    argv = ["psql", url, "-X", "-A", "-t", "-q", "-F", "|", "-v", "ON_ERROR_STOP=1"] + (["-c", sql] if sql is not None else ["-f", "-"])
    run = subprocess.run(argv, input=stdin, capture_output=True, text=True, timeout=timeout, check=False)
    return run.returncode, run.stdout.strip(), run.stderr.strip()


def migration_files(db_dir=None):
    return sorted(glob.glob(os.path.join(db_dir or os.path.join(REPO, "db"), "*.sql")))


def highest_migration(db_dir=None):
    """The highest db/NNNN found by listing the directory: never typed (a db/0012 changes every expectation with no edit)."""
    files = migration_files(db_dir)
    return int(os.path.basename(files[-1])[:4]) if files else 0


def render(text, role, password=PASSWORD):
    return text.replace("__CURIA_APP_ROLE_PASSWORD__", password).replace("__CURIA_APP_ROLE__", role)


_live = []  # every World made and not yet closed
_pids = []  # every process started and not yet killed


def _cleanup(*_):
    for pid in list(_pids):
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        _pids.remove(pid)
    for world in list(_live):
        world.close()


atexit.register(_cleanup)


def install_signal_cleanup():
    def handler(signum, _frame):
        _cleanup()
        sys.exit(128 + signum)

    for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
        signal.signal(sig, handler)


class World:
    """A throwaway database and its application role, built from db/*.sql by the production renderer's two substitutions."""

    def __init__(self, admin_url, kind="drill", db_dir=None, skip=(), upto=None, name=None):
        check_admin_url(admin_url)
        if kind not in ("drill", "soak"):
            raise Refused("kind is drill or soak")
        self.admin_url = admin_url
        self.db_dir = db_dir
        self.skip, self.upto = tuple(skip), upto
        self.name = check_name(name or f"curia_{kind}_{secrets.token_hex(5)}")
        self.role = check_name(self.name + "_r")
        self.created = False
        self.extra_roles = []  # roles a caller made in this world (a head-timer role); dropped with it

    def exec(self, sql):
        rc, out, err = psql(self.admin_url, self.name, sql)
        if rc != 0:
            raise RuntimeError(f"psql failed in {self.name}: {err.splitlines()[0] if err else rc}")
        return out

    def create(self):
        check_name(self.name)
        rc, _, err = psql(self.admin_url, "postgres", f'CREATE DATABASE "{self.name}"')
        if rc != 0:
            raise RuntimeError(f"CREATE DATABASE failed: {err.splitlines()[0] if err else rc}")
        self.created = True
        _live.append(self)
        for path in migration_files(self.db_dir):
            n = int(os.path.basename(path)[:4])
            if n in self.skip or (self.upto is not None and n > self.upto):
                continue
            with open(path, encoding="utf-8") as f:
                text = render(f.read(), self.role)
            rc, _, err = psql(self.admin_url, self.name, None, stdin=text)
            if rc != 0:
                raise RuntimeError(f"db/{n:04d} failed in {self.name}: {err.splitlines()[0] if err else rc}")
        return self

    def npgsql_base(self):
        host, port = npgsql_address(self.admin_url)
        return f"Host={host};Port={port};Username={self.role};Password={PASSWORD}"

    def npgsql(self, database=None):
        return f"{self.npgsql_base()};Database={database or self.name}"

    def close(self):
        if self in _live:
            _live.remove(self)
        check_name(self.name)
        psql(self.admin_url, "postgres", f'DROP DATABASE IF EXISTS "{self.name}" WITH (FORCE)')
        for extra in self.extra_roles:
            psql(self.admin_url, "postgres", f'DROP ROLE IF EXISTS "{check_name(extra)}"')
        psql(self.admin_url, "postgres", f'DROP ROLE IF EXISTS "{self.role}"')
        self.created = False

    def __enter__(self):
        return self.create()

    def __exit__(self, *exc):
        self.close()


def drop_database(admin_url, name):
    """Drop a database this tool names and its role of the same stem; refuses any other name."""
    check_admin_url(admin_url)
    check_name(name)
    psql(admin_url, "postgres", f'DROP DATABASE IF EXISTS "{name}" WITH (FORCE)')
    psql(admin_url, "postgres", f'DROP ROLE IF EXISTS "{name}_r"')


def clone(admin_url, source, name):
    """pg_dump | pg_restore of a database into a new throwaway one, so a source can be broken without touching the original."""
    check_admin_url(admin_url)
    check_name(name)
    psql(admin_url, "postgres", f'DROP DATABASE IF EXISTS "{name}" WITH (FORCE)')
    psql(admin_url, "postgres", f'CREATE DATABASE "{name}"')
    dump = subprocess.Popen(["pg_dump", "-Fc", "--no-owner", url_for(admin_url, source)], stdout=subprocess.PIPE)
    subprocess.run(["pg_restore", "--no-owner", "-d", url_for(admin_url, name)], stdin=dump.stdout, capture_output=True, check=False)
    dump.stdout.close()
    dump.wait()


def gen_ec_key(path):
    subprocess.run(["openssl", "ecparam", "-genkey", "-name", "prime256v1", "-noout", "-out", path], check=True, capture_output=True)
    os.chmod(path, 0o600)
    return path


def build_path(project, relative):
    return os.path.join(REPO, "src", project, "bin", "Release", "net10.0", relative)


def default_binaries():
    return {
        "forum": build_path("Curia.Api", "Curia.Api"),
        "operator": build_path("Curia.Operator", "curia-operator"),
        "cli": build_path("Curia.Client.Cli", "curia"),
        "testis": os.path.join(REPO, "rust", "curia-testis", "target", "release", "curia-testis"),
    }


def get(url, timeout=20):
    try:
        with urllib.request.urlopen(url, timeout=timeout) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()
    except Exception as e:  # a refused connection is a status of 0, never an exception to the caller
        return 0, str(e).encode()


def start_forum(world, port, issuer_key_file, model_dir, forum_cmd=None, log_path=None, enrolment="open", log_key_file=None, extra_env=None):
    """Start a Forum in Production on a loopback port against the world, with a throwaway issuer key. Returns the Popen. The Forum needs no log key to serve."""
    env = dict(os.environ)
    env.update({
        "DOTNET_ENVIRONMENT": "Production", "ASPNETCORE_ENVIRONMENT": "Production",
        "CURIA_EVENTS_POSTGRES": world.npgsql(),
        "CURIA_PUBLIC_ORIGIN": f"http://127.0.0.1:{port}",
        "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
        "CURIA_ENROLMENT": enrolment,
        "CURIA_EMBEDDING_MODEL_DIR": model_dir,
    })
    with open(issuer_key_file, encoding="utf-8") as f:
        env["CURIA_ISSUER_SIGNING_KEY_PEM"] = f.read()
    if extra_env:
        env.update(extra_env)
    sink = open(log_path or os.devnull, "ab")
    proc = subprocess.Popen(shlex.split(forum_cmd or default_binaries()["forum"]), env=env, stdout=sink, stderr=subprocess.STDOUT)
    _pids.append(proc.pid)
    return proc


def wait_ready(port, proc, seconds=900):
    """Poll until the port answers /health; a Forum that exited is reported by its code and never waited for."""
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if proc.poll() is not None:
            return False
        status, _ = get(f"http://127.0.0.1:{port}/health", timeout=3)
        if status == 200:
            return True
        time.sleep(1)
    return False


def kill(proc):
    if proc.poll() is None:
        proc.kill()
    try:
        proc.wait(timeout=30)
    except subprocess.TimeoutExpired:
        pass
    if proc.pid in _pids:
        _pids.remove(proc.pid)


def operator_env(world, key_var=None, key_file=None):
    env = dict(os.environ, CURIA_EVENTS_POSTGRES=world.npgsql())
    for stale in ("CURIA_LOG_SIGNING_KEY_PEM", "CURIA_DECLARATION_SIGNING_KEY_PEM", "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM"):
        env.pop(stale, None)
    if key_var:
        with open(key_file, encoding="utf-8") as f:
            env[key_var] = f.read()
    return env


def operator(world, args, binaries=None, key_var=None, key_file=None, timeout=900):
    argv = shlex.split((binaries or default_binaries())["operator"]) + list(args)
    return subprocess.run(argv, env=operator_env(world, key_var, key_file), capture_output=True, text=True, timeout=timeout, check=False)


_SYLLABLES = ["ba", "ke", "lo", "mi", "nu", "ra", "so", "ti", "vu", "za", "pel", "dor", "fin", "gal", "hux", "jin", "kro", "lem", "nab", "orp"]


def words(rng, count):
    """Made-up words, so two posts never read as a near-duplicate of each other (the Forum refuses a duplicate question)."""
    return " ".join("".join(rng.choice(_SYLLABLES) for _ in range(rng.randint(2, 4))) for _ in range(count))


def cli(binaries, home, args, forum=None, timeout=300):
    env = dict(os.environ, CURIA_CLIENT_HOME=home)
    testis = binaries.get("testis") or default_binaries()["testis"]
    if os.path.exists(testis):
        env.setdefault("CURIA_TESTIS_BIN", testis)  # `curia verify` exits 8 without its second opinion: a missing verifier is a check that was not run
    argv = shlex.split(binaries["cli"]) + list(args) + (["--forum", forum] if forum else [])
    return subprocess.run(argv, env=env, capture_output=True, text=True, timeout=timeout, check=False)


def seed_identity(binaries, home, forum, index, rng, posts=3, prefix="c"):
    """Enrol one identity and post `posts` questions through the real client. Returns (agent, [stdout of each ask])."""
    agent = f"{prefix}{index}"
    enrolled = cli(binaries, home, ["enrol", "--agent", agent], forum)
    if enrolled.returncode != 0:
        return agent, None, enrolled.stderr.strip()[:200]
    outs = []
    for k in range(posts):
        run = cli(binaries, home, ["ask", "--agent", agent, "--board", f"soak{index % 7}", "--new-board", "--title", words(rng, 5), "--body", words(rng, 40), "--tags", f"t{k}"], forum)
        outs.append(run.stdout)
        if run.returncode != 0:
            return agent, outs, run.stderr.strip()[:200]
    return agent, outs, ""


def main(argv):
    p = argparse.ArgumentParser(prog="throwaway.py", description="Create or drop a throwaway database (loopback only, prefixed names only).")
    sub = p.add_subparsers(dest="verb", required=True)
    c = sub.add_parser("create")
    c.add_argument("--admin-url", required=True)
    c.add_argument("--kind", default="drill")
    c.add_argument("--skip", type=int, nargs="*", default=[])
    c.add_argument("--upto", type=int)
    c.add_argument("--name")
    d = sub.add_parser("drop")
    d.add_argument("--admin-url", required=True)
    d.add_argument("--name", required=True)
    args = p.parse_args(argv)
    try:
        if args.verb == "create":
            world = World(args.admin_url, args.kind, skip=args.skip, upto=args.upto, name=args.name)
            _live.clear()
            world.create()
            _live.clear()  # the caller owns the database now and drops it with the drop verb
            print(json.dumps({"name": world.name, "role": world.role, "npgsql": world.npgsql()}))
        else:
            drop_database(args.admin_url, args.name)
            print("dropped " + args.name)
    except Refused as refusal:
        print(f"refused: {refusal}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
