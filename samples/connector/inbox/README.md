# Inbox File

A tiny OpenBoard connector, kept as the example for [CONNECTORS.md](../../../CONNECTORS.md). Each
line you write into a text file becomes a work item.

## What it does

- Each project that turns it on picks a text file and a lane (To Do unless you pick another).
- Every minute, each non-empty line in the file becomes a work item in that lane, with the line as
  its title. A file's items are added in one batch, so either all of them are added or none are.
  Then the file is emptied.
- The connector's row shows "Added 3 items" or "Nothing new".
- Test Connection checks that each project's file exists.
- It asks only for `read` and `write-tasks`. Its edits show in History as `inbox`.

## Try it

```bash
touch ~/inbox.txt
openboard connector add samples/connector/inbox --yes
openboard connector set inbox file ~/inbox.txt --project WEB
openboard connector set inbox lane "In Progress" --project WEB   # optional
openboard connector enable inbox --project WEB
openboard connector enable inbox
echo "Call the printer people" >> ~/inbox.txt
openboard connector run inbox
```

The app (or `openboard connector serve`) then runs it every minute. `openboard connector log inbox`
shows what each run did.

## How it's built

- [`connector.json`](connector.json): its id, schedule (`every: 1m`), permissions, and the two
  project settings (`file`, `lane`).
- [`bin/inbox`](bin/inbox): Python 3, no packages. It reads its settings as JSON on stdin, and
  sends `create_task` calls to `$OPENBOARD batch`. It prints `{"status": …}` or
  `{"error": …, "setting": "file"}` lines for the app, and writes the rest to stderr, which goes
  to its log.

On macOS and Linux it starts the Python script. On Windows, `bin/inbox.cmd` starts the same script
with `py -3` or `python`.
