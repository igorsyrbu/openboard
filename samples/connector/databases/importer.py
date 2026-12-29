#!/usr/bin/env python3
"""Project-scoped reconciliation over the OpenBoard CLI and provider APIs."""

import hashlib
import importlib
import json
import os
import re
import subprocess
import sys
import time
import urllib.request
from urllib.error import HTTPError


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def post(url, headers, payload, method="POST"):
    request = urllib.request.Request(url, json.dumps(payload).encode() if payload is not None else None,
                                     {"Content-Type": "application/json", **headers}, method=method)
    opener = urllib.request.build_opener(NoRedirect)
    for attempt in range(3):
        try:
            return opener.open(request, timeout=30)
        except HTTPError as error:
            # Only retry explicit rate-limit refusals. An ambiguous create must be reconciled first.
            wait = error.headers.get("Retry-After", str(2 ** attempt))
            if error.code != 429 or attempt == 2 or not wait.isdigit() or int(wait) > 15:
                raise
            error.close()
            time.sleep(max(1, int(wait)))


def board(*args, calls=None):
    data = None if calls is None else "".join(json.dumps(c) + "\n" for c in calls)
    result = subprocess.run([os.environ["OPENBOARD"], *args], input=data, capture_output=True,
                            encoding="utf-8", check=False)
    if result.returncode:
        raise ValueError(result.stderr.strip() or "OpenBoard rejected the import.")
    if calls is None:
        return json.loads(result.stdout)


FIELDS = ("status", "priority", "due", "module", "labels", "notes")
EMPTY = {"status": "todo", "priority": "none", "due": "", "module": "", "labels": [], "notes": ""}


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def snapshot(values):
    return {key: digest(value) for key, value in values.items()}


def checked(args):
    # Never let provider content masquerade as a batch result reference.
    for value in [*args.values(), *args.get("labels", [])]:
        if isinstance(value, str) and re.match(r"^\$\+?\d+\.", value):
            raise ValueError("A value resembles a reserved batch reference.")
    return args


def call(tool, **args):
    return dict(tool=tool, args=args)


def agree(name, task_id, source, values):
    return call("set_connection_state", connector=name, id=task_id,
                agreed=json.dumps(dict(source=source, hashes=snapshot(values))))


def connect(name, task_id, source, remote, url, values):
    link = checked(dict(connector=name, outside_id=remote, url=url or ""))
    return [call("connect_task", id=task_id, **link), agree(name, task_id, source, values)]


def normalize(key, value, lanes):
    if not value:
        return EMPTY[key]
    if key == "status":
        mapped = next((v for k, v in lanes.items() if k.casefold() == value.casefold()),
                      {"to do": "todo", "in progress": "doing", "not started": "todo"}.get(value.lower(), value.lower()))
        if mapped not in ("todo", "doing", "done", "backlog"):
            raise ValueError("Map the database status to an OpenBoard status in Project Settings.")
        return mapped
    if key == "priority":
        return value.lower()
    if key == "labels":
        return sorted(value if isinstance(value, list) else [value])
    if key == "due":
        return str(value)[:10]
    return str(value)


def merge(local, remote, base, direction):
    """Only send changed fields. A stale or absent baseline never wins a conflict."""
    pull, push, conflicts = {}, {}, []
    for key, value in local.items():
        other = remote[key]
        if value == other:
            continue
        if direction == "Import":
            pull[key] = other
        elif direction == "Export":
            push[key] = value
        elif base.get(key) == digest(value):
            pull[key] = other
        elif base.get(key) == digest(other):
            push[key] = value
        else:
            conflicts.append(key)
    return pull, push, conflicts


def run(name, client, projects, action=None):
    if not projects:
        raise ValueError("Enable a project and select a source in Project Settings.")
    links = board("connections", "--connector", name)
    by_remote = {item["outside_id"]: item for item in links}
    by_local = {item["id"]: item for item in links}
    sources = [p["settings"]["source"] for p in projects]
    if len(sources) != len(set(sources)):
        raise ValueError("Choose a different database for each enabled project.")
    pending = board("connector-state", name)["values"].get("conflict") if action else None
    added = updated = sent = archived = untitled = 0
    for project in projects:
        cfg = project["settings"]
        source = cfg["source"]
        direction = cfg.get("direction", "Import")
        if direction not in ("Import", "Export", "Two-way"):
            raise ValueError("Choose Import, Export or Two-way.")
        outgoing = direction != "Import"
        incoming = direction != "Export"
        lanes = cfg.get("lanes") or {}
        if isinstance(lanes, str):
            lanes = json.loads(lanes)
        if not isinstance(lanes, dict):
            raise ValueError("Status mapping must be a JSON object.")
        if any(not isinstance(v, str) or v not in ("todo", "doing", "done", "backlog") for v in lanes.values()):
            raise ValueError("Map each status to todo, doing, done or backlog.")
        reverse = {v: k for k, v in lanes.items()}
        if outgoing and len(reverse) != len(lanes):
            raise ValueError("Choose one remote status per board status for export.")
        local = {t["id"]: t for flag in ("--all", "--archived")
                 for t in board("tasks", project["key"], flag)}
        seen = set()
        identity = cfg.get("identity")
        markers = {digest([name, source, project.get("id", project["key"]), tid.split("-")[-1]]): tid
                   for tid in local}

        def local_values(tid):
            task = local[tid]
            if "notes" in mapped and task.get("has_notes"):
                task = board("show", tid)
            return dict(title=task["title"], **{k: normalize(k, task.get(k), {}) for k in mapped})

        def encode(values):
            fields = {}
            for key, value in values.items():
                if key == "title":
                    continue
                if key == "status":
                    if value not in reverse:
                        raise ValueError("Add a database status mapping for " + value)
                    value = reverse[value]
                if key == "priority":
                    value = "" if value == "none" else value.title()
                fields[mapped[key]] = value
            return fields

        for page in client.pages(source):
            schema = client.schema
            mapped = {k: cfg[k] for k in FIELDS if cfg.get(k) in schema}
            allowed = {"notes": {"text", "rich_text"}, "module": {"text", "rich_text", "select"},
                       "priority": {"text", "rich_text", "select"}, "status": {"status", "select", "text", "rich_text"},
                       "due": {"date"}, "labels": {"multi_select"}}
            for key, column in mapped.items():
                if schema[column] not in allowed[key]:
                    raise ValueError(f"Unsupported {key} column type. Check project mapping.")
            if outgoing and schema.get(identity) not in ("text", "rich_text"):
                raise ValueError("Choose a dedicated OpenBoard ID text column before exporting.")
            if len(set(mapped.values())) != len(mapped) or identity in mapped.values():
                raise ValueError("Use a separate column for each mapping.")
            calls = []
            for row in page:
                remote_id = row["id"]
                if not remote_id or remote_id in seen:
                    raise ValueError("Missing or duplicate record ID.")
                seen.add(remote_id)
                remote = dict(title=row["title"].strip(),
                              **{k: normalize(k, row["fields"].get(v), lanes) for k, v in mapped.items()})
                if not remote["title"]:
                    # A blank row is often still being written. Leave it for a later run.
                    untitled += 1
                    continue
                link = by_remote.get(remote_id)
                if not link and outgoing and row["fields"].get(identity):
                    tid = markers.get(row["fields"][identity])
                    if not tid or tid in by_local:
                        raise ValueError("An external OpenBoard ID is unknown or duplicated. Check the ID column.")
                    link = dict(id=tid, outside_id=remote_id, agreed=None)
                    board("batch", calls=connect(name, tid, source, remote_id, row.get("url"), {}))
                    by_local[tid] = link
                if not link:
                    if incoming:
                        args = {k: v for k, v in remote.items() if v or k == "title"}
                        calls.append(call("create_task", project=project["key"], **checked(args)))
                        calls.extend(connect(name, f"${len(calls)}.id", source, remote_id, row.get("url"), remote))
                        added += 1
                    continue
                tid = link["id"]
                if tid not in local:
                    raise ValueError("This database row is linked to another project.")
                state = link.get("agreed") or {}
                if state.get("source", source) != source:
                    raise ValueError("Source changed for a linked task. Review the link before syncing.")
                if local[tid].get("archived"):
                    if cfg.get("archives") and outgoing and not state.get("archived"):
                        client.archive(remote_id, True)
                        state["archived"] = True
                        board("connect-state", tid, name, json.dumps(state))
                        archived += 1
                    elif cfg.get("archives") and incoming and state.get("archived"):
                        board("restore", tid)
                        state.pop("archived")
                        board("connect-state", tid, name, json.dumps(state))
                    continue
                here = local_values(tid)
                base = state.get("hashes", {})
                pull, push, conflicts = merge(here, remote, base, direction)
                if conflicts:
                    stamp = digest([tid, source, remote_id, here, remote])
                    if pending == stamp:
                        for key in conflicts:
                            if action == "keep-local":
                                push[key] = here[key]
                            else:
                                pull[key] = remote[key]
                        pending = None
                    else:
                        board("connector-state", name, "--set", "conflict=" + stamp)
                        return {"question": dict(title="Conflicting edits on " + tid,
                            message="Both copies differ on " + ", ".join(conflicts) + ". Choose which values to keep.",
                            choices=[dict(action="keep-local", label="Keep OpenBoard"),
                                     dict(action="keep-remote", label="Keep database")])}
                if push:
                    client.update(remote_id, push.get("title"), encode(push))
                if pull:
                    calls.append(call("update_task", id=tid, **checked(pull)))
                result = {**here, **pull}
                if snapshot(result) != base or state.get("archived"):
                    calls.append(agree(name, tid, source, result))
                updated += bool(push or pull)
            if calls:
                board("batch", calls=calls)

        for marker, tid in markers.items():
            link = by_local.get(tid)
            if link:
                state = link.get("agreed") or {}
                if not cfg.get("archives") or link["outside_id"] in seen or state.get("source") != source:
                    continue
                # A missing page can also mean access was revoked. Require explicit trash evidence.
                if not client.archived(source, link["outside_id"]):
                    continue
                if not local[tid].get("archived"):
                    if state.get("archived") and outgoing:
                        client.archive(link["outside_id"], False)
                        state.pop("archived")
                    elif incoming:
                        board("archive", tid)
                        state["archived"] = True
                    board("connect-state", tid, name, json.dumps(state))
                    archived += 1
                continue
            if not outgoing or local[tid].get("archived"):
                continue
            values = local_values(tid)
            fields = encode(values)
            fields[identity] = marker
            remote_id, url = client.create(source, values["title"], fields, marker)
            board("batch", calls=connect(name, tid, source, remote_id, url, values))
            sent += 1
    status = f"Imported {added} · exported {sent} · updated {updated} · archive changes {archived}"
    return {"status": status + (f" · skipped {untitled} without a title" if untitled else "")}


def main():
    name = os.environ["OPENBOARD_CONNECTOR"]
    if name not in ("max", "notion"):
        raise ValueError("Unknown connector.")
    given = json.load(sys.stdin)
    settings = given["settings"]
    if name == "max" and not settings.get("endpoint"):
        raise ValueError("Save your Max MCP HTTPS endpoint before connecting.")
    if not settings.get("token"):
        raise ValueError(f"Save a {name.title()} token in connector settings before connecting.")
    client = importlib.import_module(name).Client(settings, post)
    if sys.argv[1] == "check":
        return dict(ok=True, message=f"Found {len(client.sources())} sources")
    if sys.argv[1:] == ["options", "statuses"]:
        return dict(options=["todo", "doing", "done", "backlog"])
    if name == "max" and sys.argv[1:] == ["options", "workspaces"]:
        return dict(options=[dict(value=w["id"] or "", label=w["name"])
                             for w in client.tool("workspaces_list")["workspaces"]])
    if sys.argv[1:] == ["options", "sources"]:
        return dict(options=client.sources())
    if sys.argv[1] == "action" and sys.argv[2] in ("keep-local", "keep-remote"):
        return run(name, client, given["projects"], sys.argv[2])
    if sys.argv[1] == "run":
        return run(name, client, given["projects"])
    raise ValueError("Unknown operation.")


if __name__ == "__main__":
    try:
        print(json.dumps(main()))
    except Exception as exc:
        if isinstance(exc, HTTPError):
            message = f"HTTP {exc.code}. Check source access, endpoint and token."
        elif isinstance(exc, ValueError) and not isinstance(exc, json.JSONDecodeError):
            message = str(exc)
        else:
            message = f"Sync failed ({type(exc).__name__}). Check the connection and field mapping."
        print(json.dumps(dict(ok=False, message=message) if sys.argv[1] == "check" else dict(error=message)))
        sys.exit(0 if sys.argv[1] == "check" else 1)
