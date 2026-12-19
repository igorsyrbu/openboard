#!/usr/bin/env python3
"""Tests Mail Triage without real mail or a real model: mail files in a temporary folder, a fake
Ollama in this process (canned answers by subject), a temporary store, and the `openboard` command.

    python3 samples/connector/mail-triage/test.py [path/to/openboard]

The default command is core/target/debug/openboard (`cd core && cargo build`).
"""
import datetime
import http.server
import importlib.machinery
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
OPENBOARD = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "core/target/debug/openboard"))

sys.dont_write_bytecode = True
loader = importlib.machinery.SourceFileLoader("mail_triage", os.path.join(HERE, "bin", "mail-triage"))
spec = importlib.util.spec_from_loader("mail_triage", loader)
mt = importlib.util.module_from_spec(spec)
loader.exec_module(mt)

ME = "pat@corp.example"
START = datetime.datetime(2026, 12, 1, 9, 0, tzinfo=datetime.timezone.utc)


def check(condition, what):
    if not condition:
        raise AssertionError(what)
    print("ok  " + what.split("\n")[0])


# --- A fake Ollama ------------------------------------------------------------------------------

def answer(decision="create", confidence="high", title="Do the thing", summary="Asked to do the thing.",
           priority="medium", due=None, resolved=False, committed=False, reason="Asked directly.", ask=False,
           details=(), steps=()):
    return {"details": list(details), "steps": list(steps), "decision": decision, "confidence": confidence, "title": title, "summary": summary,
            "priority": priority, "type": "task", "due": due, "resolved": resolved,
            "user_committed": committed, "new_ask": ask, "reason": reason}


class FakeOllama(http.server.BaseHTTPRequestHandler):
    answers = {}      # subject -> answer (the newest message's subject is matched)
    mode = "ok"       # ok, 404, garbage
    calls = 0
    prompts = []
    systems = []
    models = ["qwen3:14b"]

    def log_message(self, *args):
        pass

    def reply(self, status, body):
        data = json.dumps(body).encode() if not isinstance(body, bytes) else body
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        self.reply(200, {"models": [{"name": name} for name in FakeOllama.models]})

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        FakeOllama.calls += 1
        assert body["stream"] is False and body["think"] is False and body["options"]["temperature"] == 0
        assert body["format"]["required"] and body["keep_alive"] == "2m"
        if FakeOllama.mode == "404":
            return self.reply(404, {"error": "model not found"})
        if FakeOllama.mode == "garbage":
            return self.reply(200, {"message": {"content": "sure! here you go"}})
        prompt = body["messages"][1]["content"]
        FakeOllama.prompts.append(prompt)
        FakeOllama.systems.append(body["messages"][0]["content"])
        subject = prompt.rsplit("Subject: ", 1)[1].split("\n", 1)[0].removeprefix("RE: ")
        self.reply(200, {"message": {"role": "assistant",
                                     "content": json.dumps(FakeOllama.answers.get(subject, answer("ignore")))}})


# --- The world: a store, a mail folder, the connector -------------------------------------------

class World:
    def __init__(self, root, url):
        self.root, self.url = root, url
        self.store = os.path.join(root, "store.sqlite")
        self.mail = os.path.join(root, "mail")
        self.notes = os.path.join(root, "notified.jsonl")
        self.clock = START
        self.count = 0
        for sub in ("inbox", "sent"):
            os.makedirs(os.path.join(self.mail, sub))
        open(self.store, "w").close()
        self.ob("project-add", "Sec", "--key", "SEC")
        self.ob("lane-add", "SEC", "Triage", "--status", "todo", "--index", "0")
        self.ob("label-add", "SEC", "Email")
        self.ob("label-add", "SEC", "Needs review")
        self.ob("project-add", "Other", "--key", "OTH")
        self.ob("add", "OTH", "Leave me alone")
        self.ob("connector", "add", HERE, "--yes")
        for key, value in (("folder", self.mail), ("project", "SEC"), ("name", "Pat Lee"), ("addresses", ME),
                           ("lists", "team@corp.example"), ("ollama", url), ("since", "2026-11-01")):
            self.ob("connector", "set", "mail-triage", key, value)

    def ob(self, *args, ok=True, env=None):
        done = subprocess.run([OPENBOARD, "--store", self.store, *args], text=True, capture_output=True,
                              env=dict(os.environ, **(env or {})))
        if ok and done.returncode != 0:
            raise AssertionError("openboard {} failed: {}{}".format(" ".join(args), done.stdout, done.stderr))
        return done

    def json(self, *args):
        return json.loads(self.ob(*args).stdout)

    def run(self, *flags, ok=True, **env):
        environment = {"MAIL_TRIAGE_NOW": self.clock.isoformat(), "MAIL_TRIAGE_NOTIFY": self.notes,
                       "MAIL_TRIAGE_BUDGET": "45", "MAIL_TRIAGE_TIMEOUT": "5", **env}
        done = self.ob("connector", "run", "mail-triage", *flags, ok=ok, env=environment)
        return json.loads(done.stdout or done.stderr.removeprefix("openboard: "))

    def tick(self, minutes=1):
        self.clock += datetime.timedelta(minutes=minutes)

    def mail_file(self, conversation, subject, sender=("Sam Boss", "sam@corp.example"), to=(ME,), cc=(),
                  folder="inbox", body="<p>Please do it.</p>", age=60, raw=None, **extra):
        """Writes one Power Automate file, received a minute before the clock."""
        self.count += 1
        date = self.clock - datetime.timedelta(seconds=age)
        data = raw if raw is not None else json.dumps(dict({
            "id": "id-{}".format(self.count), "internetMessageId": "<m{}@corp>".format(self.count),
            "conversationId": conversation, "receivedDateTime": date.isoformat().replace("+00:00", "Z"),
            "subject": subject, "from": {"emailAddress": {"name": sender[0], "address": sender[1]}},
            "toRecipients": [{"emailAddress": {"address": a}} for a in to],
            "ccRecipients": [{"emailAddress": {"address": a}} for a in cc],
            "body": body, "isHtml": True}, **extra))
        path = os.path.join(self.mail, folder, "{}-{:04d}.json".format(date.strftime("%Y%m%d-%H%M%S"), self.count))
        with open(path, "w", encoding="utf-8") as file:
            file.write(data)
        os.utime(path, (date.timestamp(), date.timestamp()))
        return path

    def cards(self, *flags):
        return self.json("tasks", "SEC", "--all", *flags)

    def card(self, conversation):
        links = self.json("connections", "--connector", "outlook", "--outside-id", conversation)
        return self.json("show", links[0]["id"]) if links else None

    def pending(self, name):
        return os.listdir(os.path.join(self.mail, name))

    def notified(self):
        if not os.path.exists(self.notes):
            return []
        with open(self.notes) as file:
            return [json.loads(line) for line in file]


def calls():
    return FakeOllama.calls


# --- Unit checks --------------------------------------------------------------------------------

def parsing():
    settings = mt.settings_from({"settings": {"addresses": [ME], "skip": ["noreply@*"]}})
    odd = json.dumps({"ConversationID": "c", "SUBJECT": "Hi", "From": "Ann <ANN@x.com>",
                      "ToRecipients": "pat@corp.example; b@x.com",
                      "Body": {"contentType": "html", "content":
                               "<style>p{}</style><p>Hello&nbsp;there</p><div>From: old</div><p>quoted</p>"}})
    message = mt.parse_message(odd.encode("utf-8-sig"), "inbox", settings)
    check(message["text"] == "Hello there" and message["from"] == "ann@x.com" and message["to_me"],
          "parses any key casing, body as an object, strips HTML and quoted history\n" + repr(message))
    cp = json.dumps({"conversationId": "c", "subject": "Café", "body": "Plain\n> quoted\nmore",
                     "isHtml": False}, ensure_ascii=False).encode("cp1252")
    message = mt.parse_message(cp, "sent", settings)
    check(message["subject"] == "Café" and message["text"] == "Plain\nmore" and message["from_me"],
          "reads cp1252 files; sent/ mail is the user's")
    check(len(mt.parse_message(json.dumps({"conversationId": "c", "body": "x" * 9000}).encode(), "inbox",
                               settings)["text"]) == mt.MESSAGE_CHARS, "caps a message at 3000 characters")
    check(mt.noise(mt.parse_message(json.dumps({"conversationId": "c", "subject": "Accepted: Sync"}).encode(),
                                    "inbox", settings), settings), "meeting replies are noise")
    check(mt.valid(dict(answer(), due="2026-02-30", priority="huge"))["due"] is None,
          "the model's answer is clamped: no impossible dates, unknown priorities")


def cloud_files():
    """A file OneDrive left in the cloud (a dataless placeholder) waits, and after two minutes the
    status says why, instead of "Nothing new"."""
    root = tempfile.mkdtemp(prefix="mail-triage-cloud-")
    real_stat = os.stat
    try:
        for sub in ("inbox", "sent"):
            os.makedirs(os.path.join(root, sub))
        old = os.path.join(root, "inbox", "old.json")
        new = os.path.join(root, "inbox", "new.json")
        for path in (old, new):
            open(path, "w").close()
        moment = START

        class Placeholder:
            def __init__(self, age):
                self.st_flags, self.st_size, self.st_mtime = mt.SF_DATALESS, 500, moment.timestamp() - age
                self.st_mode = real_stat(root).st_mode & ~0o170000 | 0o100000

        ages = {old: 600, new: 30}
        os.stat = lambda path, *a, **k: Placeholder(ages[path]) if path in ages else real_stat(path, *a, **k)
        settings = mt.settings_from({"settings": {"folder": root, "addresses": [ME]}})
        added, skipped, cloud = mt.ingest(settings, mt.Cache(os.path.join(root, "cache")), START, moment)
        os.stat = real_stat
        check(added == 0 and cloud == 1 and sorted(os.listdir(os.path.join(root, "inbox"))) == ["new.json", "old.json"],
              "a file only in OneDrive waits; one older than two minutes is counted as not downloaded")
    finally:
        os.stat = real_stat
        shutil.rmtree(root)


# --- The scenarios -----------------------------------------------------------------------------

def scenarios(w):
    answers = FakeOllama.answers
    answers["Budget numbers"] = answer(title="Send budget numbers", due="2026-12-05")
    answers["Maybe yours"] = answer(confidence="low", title="Look at the vendor question")
    answers["All hands"] = answer("ignore")

    # AC1-2: a direct ask becomes one connected card in To Do; a second run changes nothing.
    w.mail_file("conv-budget", "Budget numbers")
    status = w.run()["status"]
    card = w.card("conv-budget")
    check(card and card["lane"] == "To Do" and card["labels"] == ["Email"] and card["due"] == "2026-12-05",
          "a direct ask becomes a card in To Do, labelled Email, tied to its thread\n{} {}".format(status, card))
    check("Thread: conv-budget" in card["notes"] and "From: Sam Boss <sam@corp.example>" in card["notes"],
          "the card's notes name the sender and the thread")
    log = w.ob("connector", "log", "mail-triage").stdout
    check("'Budget numbers' from Sam Boss: create, high confidence. Asked directly." in log,
          "the log says what the model decided and why\n" + log[-600:])
    check(w.pending("inbox") == [] and len(os.listdir(os.path.join(w.mail, "processed", "inbox"))) == 1,
          "the file moves to processed/ once read")
    before = calls()
    w.tick()
    check(w.run()["status"] == "Nothing new" and calls() == before and len(w.cards()) == 1,
          "AC5: a run with no new files makes no AI call and no card")

    # AC3: unsure mail goes to Triage with Needs review.
    w.mail_file("conv-maybe", "Maybe yours", to=("team@corp.example",))
    w.tick()
    w.run()
    card = w.card("conv-maybe")
    check(card["lane"] == "Triage" and sorted(card["labels"]) == ["Email", "Needs review"],
          "AC3: an unsure card goes to Triage with Needs review")

    # AC4 and D10: a reply adds exactly one dated note; lane, title, due stay.
    answers["Budget numbers"] = answer("update", summary="Sam now wants them by Friday.", due="2026-12-04")
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    card = w.card("conv-budget")
    check(card["notes"].count("**2026-12-01 · Sam Boss**") == 1 and "Deadline mentioned: 2026-12-04" in card["notes"]
          and card["lane"] == "To Do" and card["due"] == "2026-12-05" and card["title"] == "Send budget numbers",
          "AC4: a reply adds one dated note; title, due, and lane stay")

    # AC7: resolved is a note, never Done.
    answers["Budget numbers"] = answer("update", summary="Sam got them.", resolved=True)
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    card = w.card("conv-budget")
    check("Looks resolved." in card["notes"] and card["status"] == "todo", "AC7: resolved adds a note, the lane stays")

    # AC6: noise makes no AI call and no card.
    before, count = calls(), len(w.cards())
    w.mail_file("conv-noise", "Accepted: Budget sync")
    w.mail_file("conv-noise2", "Your report", sender=("Robot", "noreply@vendor.example"))
    w.mail_file("conv-noise3", "Sync", meetingMessageType="meetingRequest")
    w.tick()
    w.run()
    check(calls() == before and len(w.cards()) == count, "AC6: invites, auto-replies, skipped senders: no AI, no card")

    # Ignore: list chatter gets no card.
    w.mail_file("conv-allhands", "All hands", to=("all@corp.example",))
    w.tick()
    w.run()
    check(w.card("conv-allhands") is None, "mail the model says isn't yours gets no card")

    # AC8: Done + new question reopens to Triage (toggle on); off adds a note only.
    w.ob("done", w.card("conv-budget")["id"])
    answers["Budget numbers"] = answer("update", summary="Sam asks for Q2 too.", reason="A new question.", ask=True)
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    card = w.card("conv-budget")
    check(card["lane"] == "Triage" and "Reopened: A new question." in card["notes"],
          "AC8: a new question on a Done card moves it to Triage with a note why")
    check(any("Reopened" in e for n in w.notified() for e in n["events"]), "D15: a reopened card notifies")
    w.ob("done", card["id"])
    w.ob("connector", "set", "mail-triage", "reopen", "false")
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    card = w.card("conv-budget")
    check(card["status"] == "done" and card["notes"].count("Sam asks for Q2 too.") == 2,
          "AC8: with Reopen off, a Done card only gets the note")
    w.ob("connector", "set", "mail-triage", "reopen", "true")
    answers["Budget numbers"] = answer("update", summary="Sam says thanks.", reason="Just a thank-you.")
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    check(w.card("conv-budget")["status"] == "done", "D4: a reply with nothing new asked leaves a Done card done")

    # AC9 / D9: archived + list chatter is ignored without AI; a direct ask restores it.
    answers["Maybe yours"] = answer("update", summary="Pat, can you answer the vendor?")
    maybe = w.card("conv-maybe")["id"]
    w.ob("archive", maybe)
    before = calls()
    w.mail_file("conv-maybe", "RE: Maybe yours", to=("team@corp.example",))
    w.tick()
    w.run()
    check(calls() == before and w.json("show", maybe)["archived"], "AC9: list chatter on an archived card: nothing")
    w.mail_file("conv-maybe", "RE: Maybe yours", to=(ME,))
    w.tick()
    w.run()
    card = w.json("show", maybe)
    check(not card.get("archived") and card["lane"] == "Triage" and "Back because" in card["notes"],
          "AC9: asked directly, the archived card comes back to Triage with a note")

    # D9: a deleted card's thread comes back as a new unsure card, saying so.
    answers["Deleted one"] = answer(title="Old thing")
    w.mail_file("conv-deleted", "Deleted one")
    w.tick()
    w.run()
    w.ob("delete", w.card("conv-deleted")["id"], "--yes")
    w.mail_file("conv-deleted", "RE: Deleted one", to=("team@corp.example",))
    w.tick()
    w.run()
    check(w.card("conv-deleted") is None, "D9: list chatter on a deleted card's thread: nothing")
    w.mail_file("conv-deleted", "RE: Deleted one")
    w.tick()
    w.run()
    card = w.card("conv-deleted")
    check(card and card["lane"] == "Triage" and "An earlier card for this thread was deleted." in card["notes"],
          "D9: asked directly, a deleted card's thread gets a new card in Triage saying so")

    # D11: a thread of only your own mail needs a commitment.
    answers["My idea"] = answer(committed=False)
    w.mail_file("conv-mine", "My idea", sender=("Pat Lee", ME), folder="sent", to=("sam@corp.example",))
    w.tick()
    w.run()
    check(w.card("conv-mine") is None, "D11: your own thread without a promise gets no card")
    answers["My idea"] = answer(committed=True, title="Write up my idea")
    w.mail_file("conv-mine", "RE: My idea", sender=("Pat Lee", ME), folder="sent", to=("sam@corp.example",))
    w.tick()
    w.run()
    check(w.card("conv-mine") is not None, "D11: ... and gets one once you promise something")
    w.ob("delete", w.card("conv-mine")["id"], "--yes")
    answers["My idea"] = answer("ignore")
    w.mail_file("conv-mine", "RE: My idea", sender=("Pat Lee", ME), folder="sent", to=("sam@corp.example",))
    w.tick()
    w.run()
    check(w.card("conv-mine") is None, "D9/D11: your own uncommitted mail doesn't bring a deleted card back")

    # Model text that looks like a batch reference ("$5.00") is written as it is.
    answers["Invoice"] = answer(title="$5.00 invoice", summary="$5.00 is due.")
    w.mail_file("conv-invoice", "Invoice")
    w.tick()
    w.run()
    card = w.card("conv-invoice")
    check(card and card["title"].endswith("$5.00 invoice"), "a '$5.00' title doesn't break the batch")

    # AC10 / D5 / D6: Ollama down leaves the board alone; it waits, then catches up.
    answers["Server down"] = answer(title="Check the server")
    saved_url = w.url
    w.ob("connector", "set", "mail-triage", "ollama", "http://127.0.0.1:9")
    w.mail_file("conv-down", "Server down")
    w.tick()
    count = len(w.cards())
    status = w.run()
    check(status["status"] == "Waiting for Ollama (1 queued)" and len(w.cards()) == count,
          "AC10: Ollama down: the board is untouched and the run says it waits\n" + json.dumps(status))
    w.tick(61)
    status = w.run(ok=False)
    check("over an hour" in status.get("error", ""), "D6: after an hour it's an error")
    w.ob("connector", "set", "mail-triage", "ollama", saved_url)
    w.tick()
    w.run()
    check(w.card("conv-down") is not None, "AC10: the next run with Ollama back makes the card")

    # D5: a thread the model can't answer three times is stuck, named, and notified once.
    answers["Weird"] = answer(title="Weird one")
    FakeOllama.mode = "garbage"
    w.mail_file("conv-weird", "Weird", sender=("Ann Odd", "ann@corp.example"))
    for _ in range(2):
        w.tick()
        check("error" not in w.run(), "an unusable answer is retried")
    FakeOllama.mode = "404"
    w.tick()
    status = w.run(ok=False)
    check("'Weird' from Ann Odd" in status.get("error", ""), "D5: stuck after 3 tries; the error names it\n"
          + json.dumps(status))
    before = calls()
    FakeOllama.mode = "ok"
    w.tick()
    w.run(ok=False)
    check(calls() == before, "D5: a stuck thread isn't retried by itself")
    check(sum("Stuck: 'Weird'" in e for n in w.notified() for e in n["events"]) == 1, "D15: stuck notifies once")
    w.tick()
    w.run("--action", "retry")
    check(w.card("conv-weird") is not None, "D5: Retry Stuck Threads tries again")

    # Durable queue: a crash after reading the mail, and one after writing the board.
    answers["Crash"] = answer(title="Survive a crash")
    w.mail_file("conv-crash", "Crash")
    w.tick()
    w.run(ok=False, MAIL_TRIAGE_CRASH="ingest")
    check(w.pending("inbox") == [] and w.card("conv-crash") is None, "a crash after reading: files kept in the cache")
    w.tick()
    w.run()
    check(len([c for c in w.cards() if c["title"] == "Survive a crash"]) == 1, "... the next run makes exactly one card")
    answers["Crash"] = answer("update", summary="Second word on the crash.")
    w.mail_file("conv-crash", "RE: Crash")
    w.tick()
    w.run(ok=False, MAIL_TRIAGE_CRASH="board")
    before = calls()
    w.tick()
    w.run()
    check(w.card("conv-crash")["notes"].count("Second word on the crash.") == 1 and calls() == before,
          "D8: a crash after writing the board: no second note, no AI call")
    answers["Crash"] = answer("update", summary="Third word.")
    w.mail_file("conv-crash", "RE: Crash")
    w.tick()
    w.run(ok=False, MAIL_TRIAGE_CRASH="board")
    answers["Crash"] = answer("update", summary="Fourth word.")
    w.mail_file("conv-crash", "RE: Crash")
    w.tick()
    w.run()
    notes = w.card("conv-crash")["notes"]
    check(notes.count("Third word.") == 1 and notes.count("Fourth word.") == 1,
          "D8: newer mail before recovery: the written message isn't noted twice, the new one is noted")
    answers["Crash"] = answer("update", summary="Late word.")
    before = calls()
    w.mail_file("conv-crash", "RE: Crash", age=3600 * 24)
    w.tick()
    w.run()
    check(calls() == before + 1 and "Late word." in w.card("conv-crash")["notes"],
          "D8: a late message dated before the newest is still read")

    # AC11: a failed batch writes nothing.
    thread = {"conversation": "conv-x", "messages": {"k": dict(mt.parse_message(
        json.dumps({"conversationId": "conv-x", "subject": "x"}).encode(), "inbox",
        mt.settings_from({"settings": {}})), date="2026-12-01")}, "applied": [], "card": None}
    os.environ.update(OPENBOARD=OPENBOARD, OPENBOARD_STORE=w.store)
    count = len(w.cards())
    try:
        mt.apply(thread, answer(), (None, "none"), None, mt.settings_from({"settings": {}}), "NOPE")
        failed = False
    except mt.BoardError:
        failed = True
    check(failed and len(w.cards()) == count and w.card("conv-x") is None, "AC11: a failed batch saves nothing")

    # AC12 / D1 / D12: an unreadable file stays, then goes to failed/; fresh or empty files wait.
    bad = w.mail_file("conv-bad", "x", raw="{not json")
    odd = w.mail_file("conv-odd", "x", raw=json.dumps({"conversationId": "conv-odd", "toRecipients": 5}))
    fresh = w.mail_file("conv-fresh", "Fresh", age=3)
    empty = w.mail_file("conv-empty", "x", raw="")
    w.tick(0)
    w.run()
    check(all(os.path.exists(p) for p in (bad, fresh, empty)), "D12: fresh and empty files wait; a bad one stays")
    w.tick(16)
    w.run()
    check(os.path.exists(os.path.join(w.mail, "failed", "inbox", os.path.basename(bad))),
          "AC12: after 15 minutes an unreadable file moves to failed/")
    check(os.path.exists(os.path.join(w.mail, "failed", "inbox", os.path.basename(odd))),
          "AC12: so does one with a recipient field of an odd shape")
    check(not os.path.exists(fresh), "a file that was fresh is read once it settles")

    # AC13: the other project is untouched.
    other = w.json("tasks", "OTH", "--all")
    check(len(other) == 1 and other[0]["title"] == "Leave me alone" and
          all(h["actor"] != "mail-triage" for h in w.json("history", "OTH")["history"] + w.json("show", "OTH-1")["history"]), "AC13: no other project changes")

    # D7: a run while another holds the lock does nothing.
    handle = mt.lock(os.path.join(w.root, "MailTriage"))
    try:
        check(w.run()["status"] == "Another run is in progress", "D7: a second run at once steps aside")
    finally:
        handle.close()

    # D15: one notification per run, only for new, reopened, restored, or stuck.
    check(all(len(n["events"]) >= 1 for n in w.notified()) and
          not any("updated" in e for n in w.notified() for e in n["events"]), "D15: notes alone don't notify")
    runs_with = len(w.notified())
    w.ob("connector", "set", "mail-triage", "notify", "false")
    answers["Quiet"] = answer(title="Quiet card")
    w.mail_file("conv-quiet", "Quiet")
    w.tick()
    w.run()
    check(len(w.notified()) == runs_with, "D15: Notify off: no notification")

    # R2: the cache lost, new mail, then an old message saved again: the board's memory is kept.
    cache = mt.Cache(os.path.join(w.root, "MailTriage"))
    cache.drop({"conversation": "conv-budget"})
    w.mail_file("conv-budget", "RE: Budget numbers")
    w.tick()
    w.run()
    before = calls()
    w.mail_file("conv-budget", "Budget numbers", raw=json.dumps({
        "internetMessageId": "<m1@corp>", "conversationId": "conv-budget", "subject": "Budget numbers",
        "receivedDateTime": START.isoformat(), "from": {"emailAddress": {"address": "sam@corp.example"}},
        "toRecipients": [{"emailAddress": {"address": ME}}], "body": "Please do it."}))
    w.tick()
    w.run()
    check(calls() == before, "R2: after the cache is lost, a message the board saw isn't read again")

    # D17: once a day, finished threads and old files go after keep_days.
    w.ob("done", w.card("conv-quiet")["id"])
    w.tick(60 * 25)
    w.run()
    cache = mt.Cache(os.path.join(w.root, "MailTriage"))
    check(any(t["conversation"] == "conv-quiet" for t in cache.all()), "D17: a Done thread is kept for a while")
    w.clock += datetime.timedelta(days=31)
    for base, _, names in os.walk(os.path.join(w.mail, "processed")):
        for name in names:
            os.utime(os.path.join(base, name), (START.timestamp(), START.timestamp()))
    mine = os.path.join(w.mail, "processed", "notes.txt")
    open(mine, "w").close()
    os.utime(mine, (START.timestamp(), START.timestamp()))
    w.run()
    check(not any(t["conversation"] == "conv-quiet" for t in cache.all()), "D17: ... and forgotten after keep_days")
    check(os.path.exists(mine), "D17: cleanup leaves files it didn't put there")
    check(os.listdir(os.path.join(w.mail, "processed", "inbox")) == [], "D17: old processed files are pruned")
    check(any(t["conversation"] == "conv-down" for t in cache.all()), "D17: open cards' threads stay")


def backfill(url):
    """D14: mail from before the cutoff is kept but never read; new mail on its thread is."""
    root = tempfile.mkdtemp(prefix="mail-triage-backfill-")
    try:
        w = World(root, url)
        w.ob("connector", "set", "mail-triage", "since", "2026-12-01")
        FakeOllama.answers["Old thread"] = answer(title="Old thread card")
        w.clock = START - datetime.timedelta(days=2)
        w.mail_file("conv-old", "Old thread")
        w.clock = START + datetime.timedelta(hours=1)
        before = calls()
        w.run()
        check(calls() == before and w.card("conv-old") is None, "D14: mail before 'since' is cached without AI")
        w.mail_file("conv-old", "RE: Old thread")
        w.tick()
        w.run()
        check(w.card("conv-old") is not None, "D14: a newer message makes the old thread count")
        w.ob("connector", "set", "mail-triage", "since", "")
        w.ob("connector-state", "mail-triage", "--set", 'installed_at="2026-12-10T00:00:00+00:00"')
        w.mail_file("conv-early", "Old thread")
        w.tick()
        before = calls()
        w.run()
        check(calls() == before, "D14: with no 'since', mail before the first run is backfill")
        check("older than the start" in w.ob("connector", "log", "mail-triage").stdout,
              "D14: the log says backfilled mail was kept, not read")
    finally:
        shutil.rmtree(root)


def real_shape(url):
    """The shape "When a new email arrives (V3)" really writes with string(triggerBody()): plain
    address strings, cc left out when empty, an HTML body, a +00:00 date, routing headers, and a
    mail to yourself saved once in inbox/ and once in sent/ with the same ids. Made-up values only."""
    root = tempfile.mkdtemp(prefix="mail-triage-shape-")
    try:
        w = World(root, url)
        FakeOllama.answers["Note to self"] = answer(title="Renew the test licence", committed=True)
        FakeOllama.answers["Rack move"] = answer(title="Check the rack move plan")

        def write(folder, conversation, subject, sender, to, cc=None, number=1):
            date = w.clock - datetime.timedelta(seconds=60)
            data = {"id": "AAMk-{}".format(number), "internetMessageId": "<shape{}@corp.example>".format(number),
                    "conversationId": conversation, "receivedDateTime": date.isoformat(),
                    "subject": subject, "bodyPreview": "Hi", "importance": "normal", "isRead": False,
                    "isHtml": True, "hasAttachments": False, "attachments": [], "from": sender,
                    "toRecipients": to,
                    "body": '<html><body><div dir="ltr">Please check it.</div>'
                            '<div id="ms-outlook-mobile-signature">Sent from Outlook</div></body></html>'}
            if cc is not None:
                data["ccRecipients"] = cc
            if folder == "inbox":
                data["internetMessageHeaders"] = [{"name": "Received", "value": "from mx.corp.example"},
                                                  {"name": "From", "value": "Someone <{}>".format(sender)}]
            path = os.path.join(w.mail, folder, "{}-{}.json".format(folder, number))
            with open(path, "w", encoding="utf-8") as file:
                file.write(json.dumps(data))
            os.utime(path, (date.timestamp(), date.timestamp()))

        settings = mt.settings_from({"settings": {"addresses": [ME]}})
        write("inbox", "conv-self", "Note to self", ME, ME, number=1)
        write("sent", "conv-self", "Note to self", ME, ME, number=1)
        write("inbox", "conv-rack", "Rack move", "lee@corp.example", "team@corp.example; ann@corp.example",
              cc="kim@corp.example; " + ME, number=2)
        with open(os.path.join(w.mail, "inbox", "inbox-2.json"), "rb") as file:
            message = mt.parse_message(file.read(), "inbox", settings)
        check(message["from"] == "lee@corp.example" and message["to_me"] and not message["from_me"]
              and message["cc"] == ["kim@corp.example", ME] and message["text"].startswith("Please check it.")
              and message["date"].startswith((w.clock - datetime.timedelta(seconds=60)).date().isoformat()),
              "real shape: string addresses, cc-only mail is to me, HTML body, +00:00 date\n" + repr(message))
        FakeOllama.prompts.clear()
        w.run()
        check(w.card("conv-self") and w.card("conv-rack") and len(w.cards()) == 2,
              "real shape: a cc-only ask and a mail to yourself each make one card")
        self_prompt = next(p for p in FakeOllama.prompts if "Note to self" in p)
        check(self_prompt.count("Subject: Note to self") == 1,
              "real shape: the inbox and sent copies of one mail are read as one message")
        check(w.pending("inbox") == [] and w.pending("sent") == [] and not os.path.exists(os.path.join(w.mail, "failed")),
              "real shape: every file is read, none fails")
    finally:
        shutil.rmtree(root)


def guide_and_learning(url):
    """Fuller cards, the user's guide in the prompt, and lessons from what the user changed on cards."""
    root = tempfile.mkdtemp(prefix="mail-triage-learn-")
    try:
        w = World(root, url)
        answers, systems = FakeOllama.answers, FakeOllama.systems
        answers["Case P100 dispatched"] = answer(
            title="Look at case P100", priority="medium",
            details=["Case: P100", "Customer: ACME", "", 7], steps=["Open the case", "Call the site"])
        body = ('<p>Case P100 is yours.</p><p><a href="https://portal.example/case/P100">Open case</a> '
                '<a href="https://portal.example/unsubscribe">Unsubscribe</a> '
                '<a href="mailto:x@corp.example">Mail us</a></p>')
        w.mail_file("conv-p100", "Case P100 dispatched", sender=("Portal", "portal@corp.example"), body=body)
        w.run()
        guide = os.path.join(root, "MailTriage", "guide.md")
        check(os.path.exists(guide), "a starter guide is made beside the store")
        check("'s guide" not in systems[-1], "the starter guide is all comments, so the model gets none of it")
        notes = w.card("conv-p100")["notes"]
        check("**Details**\n- Case: P100\n- Customer: ACME\n- 7\n" in notes and "- [ ] Call the site" in notes,
              "the card lists the details and next steps\n" + notes)
        check("[Open case](https://portal.example/case/P100)" in notes and "unsubscribe" not in notes
              and "mailto" not in notes, "the card links the mail's links, not unsubscribe or mailto")
        check("**Latest email**" in notes and "> Case P100 is yours." in notes,
              "the card quotes the newest email")

        with open(guide, "w") as file:
            file.write("# Rules\n<!-- secret example -->\n- Portal mail is mine only when dispatched to me.\n"
                       "## Empty\n<!-- nothing -->\n")
        answers["Case P200 dispatched"] = answer(title="Look at case P200", confidence="low")
        w.mail_file("conv-p200", "Case P200 dispatched", sender=("Portal", "portal@corp.example"))
        w.tick()
        w.run()
        check("Portal mail is mine only when dispatched to me." in systems[-1] and "secret example" not in
              systems[-1] and "## Empty" not in systems[-1], "the guide goes to the model without its comments")

        p100, p200 = w.card("conv-p100")["id"], w.card("conv-p200")["id"]
        w.ob("edit", p100, "--title", "P100 · ACME · Check dispatch", "--priority", "urgent")
        w.ob("archive", p200)
        w.tick(11)
        answers["Case P300 dispatched"] = answer(title="Look at case P300")
        w.mail_file("conv-p300", "Case P300 dispatched", sender=("Portal", "portal@corp.example"))
        w.run()
        taught = systems[-1]
        check("renamed it 'P100 · ACME · Check dispatch'" in taught and "priority medium was changed to urgent"
              in taught, "a renamed, reprioritised card teaches the next prompt\n" + taught[-900:])
        check("threw the card away" in taught, "an archived unfinished card teaches 'not mine'")
        check("Learned from " + p100 in w.ob("connector", "log", "mail-triage").stdout, "the log names each lesson")

        w.ob("edit", p100, "--title", "Look at case P100")
        w.tick(11)
        answers["Case P400 dispatched"] = answer(title="Look at case P400")
        w.mail_file("conv-p400", "Case P400 dispatched", sender=("Portal", "portal@corp.example"))
        w.run()
        check("renamed it" not in systems[-1] and "changed to urgent" in systems[-1],
              "changing a field back takes its lesson away")

        check("Forgot 2 learned corrections" in w.run("--action", "forget")["status"], "Forget clears the lessons")
        answers["Case P500 dispatched"] = answer(title="Look at case P500")
        w.mail_file("conv-p500", "Case P500 dispatched", sender=("Portal", "portal@corp.example"))
        w.tick()
        w.run()
        check("Corrections" not in systems[-1], "after Forget the model gets no corrections")
    finally:
        shutil.rmtree(root)


def checks(url):
    root = tempfile.mkdtemp(prefix="mail-triage-check-")
    try:
        w = World(root, url)
        answer_of = lambda: w.json("connector", "run", "mail-triage", "--check")["answer"]
        check(answer_of()["ok"], "check: all good")
        w.ob("connector", "set", "mail-triage", "model", "llama9")
        check("no model llama9" in answer_of()["message"], "AC14: check names a missing model")
        w.ob("connector", "set", "mail-triage", "model", "qwen3:14b")
        w.ob("connector", "set", "mail-triage", "ollama", "http://127.0.0.1:9")
        check("doesn't answer" in answer_of()["message"], "AC14: check says Ollama doesn't answer")
        w.ob("connector", "set", "mail-triage", "ollama", url)
        w.ob("connector", "set", "mail-triage", "unsure_lane", "Nowhere")
        check("no lane 'Nowhere'" in answer_of()["message"], "D16: check names a missing lane")
        check("no lane 'Nowhere'" in w.run(ok=False).get("error", ""), "D16: so does run")
        w.ob("connector", "set", "mail-triage", "folder", os.path.join(root, "nope"))
        check("has no inbox/" in answer_of()["message"], "AC14: check says the folder is missing")
    finally:
        shutil.rmtree(root)


def main():
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), FakeOllama)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:{}".format(server.server_address[1])
    root = tempfile.mkdtemp(prefix="mail-triage-")
    try:
        parsing()
        cloud_files()
        scenarios(World(root, url))
        backfill(url)
        real_shape(url)
        guide_and_learning(url)
        checks(url)
    except AssertionError as error:
        print("FAIL " + str(error))
        return 1
    finally:
        server.shutdown()
        shutil.rmtree(root)
    print("all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
