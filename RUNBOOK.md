# Runbook

Commands for building OpenBoard on this Mac and keeping Mail Triage and its local model running,
without losing what it has learned. For the connector's own behaviour, see
[samples/connector/mail-triage/README.md](samples/connector/mail-triage/README.md).

## Where things live

| What | Where |
|---|---|
| Board data | `~/Library/Application Support/OpenBoard/OpenBoard.sqlite` (with `-wal` and `-shm`) |
| Daily JSON backups (the app makes them) | `~/Library/Application Support/OpenBoard/Backups/` |
| Installed connector | `~/Library/Application Support/OpenBoard/Connectors/mail-triage/` |
| Connector settings | inside the board data; see them with `openboard connector show mail-triage` |
| **What Mail Triage knows** | `~/Library/Application Support/OpenBoard/MailTriage/` |
| &nbsp;&nbsp;your guide | `MailTriage/guide.md` |
| &nbsp;&nbsp;learned corrections | `MailTriage/lessons.json` |
| &nbsp;&nbsp;every thread read, and what each card first said | `MailTriage/threads/` |
| The app `mac/build.sh` installs | `~/Applications/OpenBoard.app` |
| The `openboard` command | `~/.local/bin/openboard`, a link into that app |
| Ollama models | `~/.ollama/models/` |
| Ollama log | `$(brew --prefix)/var/log/ollama.log` |

`MailTriage/` is the folder to protect. Rebuilding the app, updating or reinstalling the
connector, and restarting Ollama never touch it. `connector reset` and `connector remove` don't
either, but they drop the settings, so back up first.

## Back up and restore

Back up before anything risky (a big upgrade, a reset, a new Mac):

```bash
cd ~/Library/Application\ Support/OpenBoard
stamp=$(date +%Y%m%d-%H%M)
mkdir -p ~/OpenBoard-backups
/usr/bin/sqlite3 OpenBoard.sqlite ".backup '$HOME/OpenBoard-backups/OpenBoard-$stamp.sqlite'"  # safe while the app runs
tar -czf ~/OpenBoard-backups/MailTriage-$stamp.tgz MailTriage
openboard connector show mail-triage > ~/OpenBoard-backups/mail-triage-settings-$stamp.json
```

Restore the learned material (quit OpenBoard first so no run is halfway):

```bash
cd ~/Library/Application\ Support/OpenBoard
mv MailTriage MailTriage.before-restore            # keep the current one until you're happy
tar -xzf ~/OpenBoard-backups/MailTriage-<stamp>.tgz
```

Only the guide and corrections matter to you? `guide.md` and `lessons.json` can be copied on their
own. Without `threads/`, the connector reads recent threads again: cards already tied to a thread
are found again and get no second card, but cards made before the restore can't teach new
corrections.

Restore the whole board from a backup (quit OpenBoard first):

```bash
cd ~/Library/Application\ Support/OpenBoard
mkdir -p old && mv OpenBoard.sqlite* old/
cp ~/OpenBoard-backups/OpenBoard-<stamp>.sqlite OpenBoard.sqlite
```

## Build OpenBoard

Once: the Command Line Tools (`xcode-select --install`) and Rust (`brew install rustup && rustup-init -y`).
`mac/build.sh` finds Rust in `/opt/homebrew/opt/rustup/bin` by itself.

```bash
cd ~/Developer/Learnings/openboard
git switch main && git pull
mac/build.sh --open        # build, install to ~/Applications/OpenBoard.app, restart the app
```

| Command | Does |
|---|---|
| `mac/build.sh` | release build and install |
| `mac/build.sh --open` | the same, then restarts the app |
| `mac/build.sh --debug` | quicker debug build |
| `mac/build.sh --dmg` | also writes `dist/OpenBoard-<version>.dmg` |
| `mac/build.sh --clean` | removes build output only; the app and your data stay |
| `cd core && cargo test` | the Rust tests (add `/opt/homebrew/opt/rustup/bin` to `PATH` first) |

There is also an older copy in `/Applications/OpenBoard.app`. Builds go to `~/Applications`; open
that one (or remove the `/Applications` copy) so you don't run an old version by accident.

A build fails? Run `mac/build.sh --clean`, then `mac/build.sh` again. Your data isn't touched.

## Update Mail Triage

After pulling a newer version of the connector:

```bash
cd ~/Developer/Learnings/openboard
python3 samples/connector/mail-triage/test.py              # optional: its checks, on a temporary store
openboard connector add samples/connector/mail-triage --yes # update; settings, guide, lessons kept
openboard connector run mail-triage --check                 # should say "Reads … cards go to SEC."
```

## Ollama (the local model)

Ollama runs as a Homebrew service and starts at login.

| Do | Command |
|---|---|
| Is it up? | `brew services list \| grep ollama` and `curl -s 127.0.0.1:11434/api/tags` |
| Is the model loaded now? | `ollama ps` (it unloads 2 minutes after the last email; that's normal) |
| Restart Ollama | `brew services restart ollama` |
| Stop / start | `brew services stop ollama` / `brew services start ollama` |
| Unload a stuck model | `ollama stop qwen3:14b` |
| Model missing or broken | `ollama rm qwen3:14b && ollama pull qwen3:14b` |
| Try the model by hand | `ollama run qwen3:14b "Say hi"` |
| Its log | `tail -f "$(brew --prefix)/var/log/ollama.log"` |
| Upgrade | `brew upgrade ollama && brew services restart ollama` |

None of these touch the guide or the lessons; they live in OpenBoard's folder, not Ollama's.
While Ollama is down, mail waits and nothing is lost; the connector says "Waiting for Ollama".

## Mail Triage stopped working

Go down the list; each step is safe.

1. **What does it say?** `openboard connector show mail-triage` (last run, status, error) and
   `openboard connector log mail-triage` (one line per thread: decision, confidence, reason).
2. **Is it on?** `openboard connector enable mail-triage`. It runs while the OpenBoard app is open.
   With the app closed, `openboard connector serve` runs it in a terminal instead (one of the two
   at a time).
3. **Run it now:** `openboard connector run mail-triage`, and check its setup with `--check`.
4. **Ollama:** `brew services restart ollama`, then step 3.
5. **Mail isn't arriving:** check that the Power Automate flows ran, and that new files appear in
   the OneDrive `OpenBoard/Mail/inbox` folder. "Still only in OneDrive" means: right-click the
   `OpenBoard` folder in Finder, **Always Keep on This Device**.
6. **Threads stuck:** `openboard connector run mail-triage --action retry`.
7. **The model decides badly:** edit the guide (`openboard connector run mail-triage --action
   edit-guide`), or correct the cards and let it learn. If the learned corrections went wrong,
   back up, then `--action forget` clears only `lessons.json`.
8. **Still broken:** back up (above), then reinstall: `openboard connector add
   samples/connector/mail-triage --yes`. Last resort, `openboard connector reset mail-triage --yes`
   clears its settings (not `MailTriage/`); set them again from the saved settings JSON.

Never delete `MailTriage/` to "start fresh" without a backup: it holds the guide, the lessons, and
what each card first said.
