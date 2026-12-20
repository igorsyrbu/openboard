#!/usr/bin/env python3
"""Finish work items when all their GitHub PR evidence links have merged."""
import json
import os
import re
import subprocess
import sys
from datetime import datetime
from urllib.request import Request, urlopen


def board(*args, data=None):
    result = subprocess.run([os.environ["OPENBOARD"], *args], capture_output=True, input=data,
                            encoding="utf-8", timeout=30, check=True)
    return json.loads(result.stdout)


def open_tasks(key):
    items = board("tasks", key)
    # Task summaries omit links. Read details in batches to avoid a process per task.
    for start in range(0, len(items), 50):
        calls = [json.dumps({"tool": "get_task", "args": {"id": item["id"]}})
                 for item in items[start:start + 50]]
        yield from board("batch", data="\n".join(calls) + "\n")["answers"]


def linked(task, repo):
    if task.get("archived") or task["status"] == "done" or task.get("agent_session") in ("working", "blocked"):
        return set()
    numbers = set()
    for link in task.get("links", []):
        if link["kind"] != "evidence":
            continue
        url = link["target"]
        if not re.match(r"https?://github\.com/[^/]+/[^/]+/pull/", url, re.I):
            continue
        match = re.fullmatch(r"https://github\.com/([^/]+/[^/]+)/pull/([1-9][0-9]*)/?(?:[?#].*)?", url, re.I)
        # A PR in another repository or an ambiguous link must not allow partial completion.
        if not match or match[1].lower() != repo:
            return set()
        numbers.add(int(match[2]))
    return numbers


def merged_pulls(repo, numbers):
    # Page through open and closed PRs together so an open PR won't require scanning
    # the entire closed history. Only repository names go to GitHub.
    remaining = set(numbers)
    merged = {}
    page = 1
    while remaining:
        url = (f"https://api.github.com/repos/{repo}/pulls"
               f"?state=all&sort=created&direction=desc&per_page=100&page={page}")
        with urlopen(Request(url, headers={"User-Agent": "OpenBoard-GitHub-merges"}), timeout=15) as response:
            pulls = json.load(response)
            more = 'rel="next"' in response.headers.get("Link", "")
        for pr in pulls:
            number = pr["number"]
            if number not in remaining:
                continue
            if pr["html_url"].lower() != f"https://github.com/{repo}/pull/{number}":
                raise ValueError(f"Unexpected repository for {repo}#{number}")
            remaining.remove(number)
            if pr["merged_at"]:
                datetime.strptime(pr["merged_at"], "%Y-%m-%dT%H:%M:%SZ")
                merged[number] = pr["merged_at"]
        if not more or not pulls:
            break
        page += 1
    return merged


def sync(projects, check):
    if not projects:
        raise ValueError("Enable the connector for a project and set its public GitHub repository.")
    by_repo = {}
    for project in projects:
        repo = project["settings"]["repository"].strip().lower()
        if not re.fullmatch(r"[a-z0-9-]+/[a-z0-9_.-]+", repo) or repo.split("/")[1] in (".", ".."):
            raise ValueError("Enter a public GitHub repository as owner/repo.")
        tasks = by_repo.setdefault(repo, {})
        for item in open_tasks(project["key"]):
            numbers = linked(item, repo)
            if numbers:
                tasks[item["id"]] = numbers

    ready = []
    for repo, tasks in by_repo.items():
        merged = merged_pulls(repo, set().union(*tasks.values()))
        for task_id, numbers in tasks.items():
            if numbers <= merged.keys():
                ready.append((task_id, repo, {n: merged[n] for n in sorted(numbers)}))
    if check:
        return {"ok": True, "message": f"Checked {sum(map(len, by_repo.values()))} linked tasks. {len(ready)} ready."}

    completed = 0
    for task_id, repo, merges in ready:
        # A user or agent may have changed the task during the network request.
        if linked(board("show", task_id), repo) != merges.keys():
            continue
        note = "\n".join(f"- [PR #{n}](https://github.com/{repo}/pull/{n}) merged {when}"
                         for n, when in merges.items())
        board("edit", task_id, "--status", "done", "--append-notes", note)
        completed += 1
    return {"status": f"Moved {completed} tasks to Done."}


if __name__ == "__main__":
    check = sys.argv[1] == "check"
    try:
        if sys.argv[1] not in ("run", "check"):
            raise ValueError("Expected run or check.")
        print(json.dumps(sync(json.load(sys.stdin)["projects"], check)))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        message = str(error)
        print(json.dumps({"ok": False, "message": message} if check else {"error": message}))
        sys.exit(1)
