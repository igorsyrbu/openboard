#!/usr/bin/env python3
"""Tests S3 Sync without a real bucket: a small S3 server in this process (it checks every
request's signature), three stores in a temporary folder, and the `openboard` command.

    python3 samples/connector/s3/test.py [path/to/openboard]

The default command is core/target/debug/openboard (`cd core && cargo build`).
"""
import hashlib
import http.server
import importlib.machinery
import importlib.util
import json
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import threading
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
OPENBOARD = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "core/target/debug/openboard"))

loader = importlib.machinery.SourceFileLoader("s3", os.path.join(HERE, "bin", "s3"))
spec = importlib.util.spec_from_loader("s3", loader)
s3 = importlib.util.module_from_spec(spec)
loader.exec_module(s3)
sys.dont_write_bytecode = True

ACCESS, SECRET = "test-access", "test-secret/key+1"


def check(condition, what):
    if not condition:
        raise AssertionError(what)
    print("ok  " + what.split("\n")[0])


# --- Signing, against the examples in AWS's S3 Signature Version 4 documentation -------------

def signing_examples():
    access, secret = "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
    empty = hashlib.sha256(b"").hexdigest()
    host = "examplebucket.s3.amazonaws.com"
    headers = {"host": host, "range": "bytes=0-9", "x-amz-content-sha256": empty, "x-amz-date": "20130524T000000Z"}
    got = s3.sign("GET", host, "/test.txt", "", headers, empty, access, secret, "us-east-1", "20130524T000000Z")
    check(got.endswith("Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41"),
          "signs AWS's GET Object example\n" + got)
    headers = {"host": host, "x-amz-content-sha256": empty, "x-amz-date": "20130524T000000Z"}
    got = s3.sign("GET", host, "/", "max-keys=2&prefix=J", headers, empty, access, secret, "us-east-1",
                      "20130524T000000Z")
    check(got.endswith("Signature=34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7"),
          "signs AWS's ListObjects example\n" + got)


# --- A small S3 server: path-style buckets, GET/PUT/list, signatures checked -----------------

class FakeS3(http.server.BaseHTTPRequestHandler):
    objects = {}
    buckets = {"boards"}
    requests = 0

    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", kind="application/xml"):
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def error(self, status, code):
        self.reply(status, "<Error><Code>{0}</Code><Message>{0}</Message></Error>".format(code).encode())

    def authorized(self, body):
        FakeS3.requests += 1
        found = re.fullmatch(r"AWS4-HMAC-SHA256 Credential=([^/]+)/(\d{8})/([^/]+)/s3/aws4_request, "
                             r"SignedHeaders=([^,]+), Signature=[0-9a-f]{64}", self.headers.get("Authorization", ""))
        if not found:
            self.error(403, "AccessDenied")
            return False
        access, _, region, signed = found.groups()
        if access != ACCESS:
            self.error(403, "InvalidAccessKeyId")
            return False
        if self.headers["x-amz-content-sha256"] != hashlib.sha256(body).hexdigest():
            self.error(400, "XAmzContentSHA256Mismatch")
            return False
        path, _, query = self.path.partition("?")
        headers = {name: self.headers[name] for name in signed.split(";")}
        expected = s3.sign(self.command, headers["host"], path, query, headers, hashlib.sha256(body).hexdigest(),
                               ACCESS, SECRET, region, self.headers["x-amz-date"])
        if expected != self.headers["Authorization"]:
            self.error(403, "SignatureDoesNotMatch")
            return False
        return True

    def target(self):
        path, _, query = self.path.partition("?")
        bucket, _, key = urllib.parse.unquote(path.lstrip("/")).partition("/")
        return bucket, key, urllib.parse.parse_qs(query)

    def do_PUT(self):
        body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
        if not self.authorized(body):
            return
        bucket, key, _ = self.target()
        if bucket not in self.buckets:
            return self.error(404, "NoSuchBucket")
        FakeS3.objects[(bucket, key)] = body
        self.reply(200)

    def do_GET(self):
        if not self.authorized(b""):
            return
        bucket, key, query = self.target()
        if bucket not in self.buckets:
            return self.error(404, "NoSuchBucket")
        if key:
            body = FakeS3.objects.get((bucket, key))
            return self.reply(200, body, "application/octet-stream") if body is not None else self.error(404, "NoSuchKey")
        # ListObjectsV2, two keys a page, so paging is tested too.
        prefix = query.get("prefix", [""])[0]
        keys = sorted(k for (b, k) in FakeS3.objects if b == bucket and k.startswith(prefix))
        start = int(query.get("continuation-token", ["0"])[0])
        page = keys[start:start + 2]
        more = start + 2 < len(keys)
        xml = ['<?xml version="1.0"?><ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">']
        xml += ["<Contents><Key>{}</Key></Contents>".format(k) for k in page]
        xml.append("<IsTruncated>{}</IsTruncated>".format("true" if more else "false"))
        if more:
            xml.append("<NextContinuationToken>{}</NextContinuationToken>".format(start + 2))
        xml.append("</ListBucketResult>")
        self.reply(200, "".join(xml).encode())


# --- Devices ----------------------------------------------------------------------------------

class Device:
    def __init__(self, root, name, endpoint, passphrase="correct horse battery staple", secret=SECRET):
        self.folder = os.path.join(root, name)
        os.makedirs(self.folder)
        self.store = os.path.join(self.folder, "store.sqlite")
        open(self.store, "w").close()
        self.ob("connector", "add", os.path.join(HERE), "--yes")
        for key, value in (("endpoint", endpoint), ("bucket", "boards"), ("region", "us-east-1"),
                           ("device_name", "Mac " + name)):
            self.ob("connector", "set", "s3", key, value)
        for key, value in (("access_key", ACCESS), ("secret_key", secret), ("passphrase", passphrase)):
            self.ob("connector", "set", "s3", key, stdin=value)

    def ob(self, *args, stdin=None, ok=True):
        env = dict(os.environ, OPENBOARD_SECRETS="file", OPENBOARD_ACTOR="tester")
        done = subprocess.run([OPENBOARD, "--store", self.store, *args], input=stdin, text=True,
                              capture_output=True, env=env)
        if ok and done.returncode != 0:
            raise AssertionError("openboard {} failed: {}{}".format(" ".join(args), done.stdout, done.stderr))
        return done

    def json(self, *args):
        return json.loads(self.ob(*args).stdout)

    def sync(self):
        return json.loads(self.ob("connector", "run", "s3").stdout)["status"]

    def board(self):
        export = self.json("export")
        tasks = {(t["id"], t["title"], t["priority"], t["lane_id"], tuple(sorted(t.get("label_ids", []))),
                  t.get("archived_at") is not None) for t in export["tasks"]}
        named = {section: {(row["id"], row["name"]) for row in export[section]}
                 for section in ("projects", "lanes", "labels", "modules")}
        return tasks, named


def main():
    signing_examples()
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), FakeS3)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    endpoint = "http://127.0.0.1:{}".format(server.server_address[1])
    root = tempfile.mkdtemp(prefix="s3-test-")
    try:
        a = Device(root, "A", endpoint)
        # A board from before the change feed existed: its rows have no change lines.
        a.ob("import", os.path.join(REPO, "samples", "sample-data.json"))
        with sqlite3.connect(a.store) as db:
            db.execute("DELETE FROM change_feed")
            db.execute("DELETE FROM field_clock")
        b = Device(root, "B", endpoint)

        check(a.sync() == "Up to date", "A sends its board as a base (no change lines yet)")
        check(b.sync().startswith("Received"), "B receives A's board")
        check(a.board() == b.board(), "A and B have the same board")
        check(len(b.board()[0]) == 56, "B has all 56 work items")

        # Edits on both sides, including a new item, a move, labels, and an archive.
        task = b.json("tasks", "WEB")[0]["id"]
        other = b.json("tasks", "WEB")[1]["id"]
        b.ob("edit", task, "--title", "Renamed on B", "--priority", "urgent")
        a.ob("add", "WEB", "Made on A", "--label", "Bug")
        a.ob("move", other, "doing")
        a.ob("archive", b.json("tasks", "HOME")[0]["id"])
        b.sync(), a.sync(), b.sync()
        check(a.board() == b.board(), "edits from both devices meet")
        check(any(t[1] == "Renamed on B" for t in a.board()[0]), "A has B's rename")
        check(any(t[1] == "Made on A" for t in b.board()[0]), "B has A's new item")

        # The same field changed on both: the later edit wins on both.
        a.ob("edit", task, "--title", "A's title")
        b.ob("edit", task, "--title", "B's later title")
        a.sync(), b.sync(), a.sync()
        titles = {d.json("show", task)["title"] for d in (a, b)}
        check(titles == {"B's later title"}, "the later edit wins everywhere: {}".format(titles))

        # Nothing is sent back: a device sends only what it made.
        before = len(FakeS3.objects)
        check(a.sync() == "Up to date" and b.sync() == "Up to date", "nothing echoes back")
        check(len(FakeS3.objects) == before, "no new objects when nothing changed")

        # A third device joins late and gets everything, then its own edit reaches the others.
        c = Device(root, "C", endpoint)
        c.sync()
        check(c.board() == a.board(), "a device that joins later gets the whole board")
        c.ob("edit", task, "--title", "From C")
        c.sync(), a.sync(), b.sync()
        check({d.json("show", task)["title"] for d in (a, b, c)} == {"From C"}, "three devices agree")

        check_answer = json.loads(a.ob("connector", "run", "s3", "--check").stdout)["answer"]
        check(check_answer["ok"] and "2 other devices (Mac B, Mac C)" in check_answer["message"],
              "check names the other devices: " + check_answer["message"])

        # The bucket holds only ciphertext.
        stored = b"".join(body for (_, key), body in FakeS3.objects.items() if key.endswith(".enc"))
        check(b"Renamed on B" not in stored and b"From C" not in stored and b"WEB" not in stored,
              "no board text in the bucket")

        # Mistakes point at the setting to fix.
        wrong = Device(root, "D", endpoint, passphrase="another passphrase")
        done = wrong.ob("connector", "run", "s3", "--check", ok=False)
        check(done.returncode == 1 and '"setting": "passphrase"' in done.stderr, "a wrong passphrase is named")
        wrong.ob("connector", "set", "s3", "passphrase", stdin="correct horse battery staple")
        wrong.ob("connector", "set", "s3", "secret_key", stdin="not the key")
        done = wrong.ob("connector", "run", "s3", ok=False)
        check('"setting": "secret_key"' in done.stderr, "a wrong secret key is named")
        wrong.ob("connector", "set", "s3", "secret_key", stdin=SECRET)
        wrong.ob("connector", "set", "s3", "bucket", "nope")
        done = wrong.ob("connector", "run", "s3", ok=False)
        check('"setting": "bucket"' in done.stderr, "a missing bucket is named")
        print("all passed ({} requests)".format(FakeS3.requests))
    finally:
        server.shutdown()
        shutil.rmtree(root)


if __name__ == "__main__":
    main()
