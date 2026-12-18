"""Prepare two independent, self-contained connector folders for installation."""

import json
from pathlib import Path
import sys


def package(root, name):
    source = Path(__file__).parent
    folder = root / name
    folder.mkdir(parents=True, exist_ok=False)
    for filename in ("importer.py", name + ".py"):
        (folder / filename).write_bytes((source / filename).read_bytes().removeprefix(b"\xef\xbb\xbf").replace(b"\r\n", b"\n"))
    (folder / "importer.py").chmod(0o755)
    launcher = """@echo off
setlocal
set PYTHONUTF8=1
where py >nul 2>&1
if errorlevel 1 goto python
py -3 "%~dp0importer.py" %*
exit /b %ERRORLEVEL%
:python
python "%~dp0importer.py" %*
exit /b %ERRORLEVEL%
"""
    (folder / "run.cmd").write_text(launcher, encoding="ascii")
    settings = []
    if name == "max":
        settings.append(dict(key="endpoint", label="Max MCP HTTPS endpoint", type="url", default="https://max.wareed.io/mcp", required=True))
    settings.append(dict(key="token", type="secret", required=True,
                         label="Max bearer token" if name == "max" else "Notion integration token"))
    if name == "max":
        settings.append(dict(key="workspace", label="Workspace (optional)", type="text", options_from="workspaces"))
    fields = [dict(key="source", label="Data source" if name == "notion" else "Database",
                   type="choice", required=True, options_from="sources")]
    fields.extend([
        dict(key="direction", label="Direction", type="choice", default="Import",
             options=["Import", "Export", "Two-way"], help="Export and Two-way send existing project tasks to the selected database."),
        dict(key="archives", label="Sync reversible archives", type="toggle", default=False),
        dict(key="identity", label="External text column for OpenBoard IDs", type="text",
             help="For exports, choose a dedicated text column to recover interrupted creates."),
    ])
    for key, label, default in (("status", "Status property", "Status"), ("due", "Due date property", "Date" if name == "max" else "Due"),
                                ("notes", "Notes property", "Notes"), ("module", "Module property", ""),
                                ("labels", "Labels property", "Tags" if name == "max" else ""), ("priority", "Priority property", "")):
        fields.append(dict(key=key, label=label, type="text", default=default))
    lanes = {"Not started": "todo", "In progress": "doing", "Done": "done"}
    fields.append(dict(key="lanes", label="Database status to board status", type="mapping",
                       options_from="statuses", default=lanes,
                       help="Map each database status to todo, doing, done or backlog."))

    manifest = dict(contract=1, id=name, name=name.title() + " Sync", version="0.2.0",
                    run=dict(windows="run.cmd", macos="importer.py", linux="importer.py"),
                    mode="schedule", every="15m", check=True, settings=settings, project_settings=fields,
                    actions=[dict(id="keep-local", label="Keep OpenBoard", hidden=True),
                             dict(id="keep-remote", label="Keep database", hidden=True)],
                    permissions=["network", "read", "write-tasks", "links"])
    (folder / "connector.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    return folder


PROVIDERS = [name for name in ("notion", "max") if (Path(__file__).parent / (name + ".py")).exists()]


if __name__ == "__main__":
    for provider in PROVIDERS:
        print(package(Path(sys.argv[1]), provider))
