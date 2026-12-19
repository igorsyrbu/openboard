# Mail Triage

Turns the work email that is yours into cards, and keeps each card up to date as its thread goes
on. It's for Microsoft 365 mail you can't reach through an API: two Power Automate flows save each
email as a file in OneDrive, OneDrive brings the files to your Mac, and a model running on your Mac
in [Ollama](https://ollama.com) reads each thread that has new mail.

It's one Python file with no packages (Python 3.9 or newer).

## What it does

Every minute:

1. **Reads** the new files in `inbox/` and `sent/`, keeps each message in its own cache (beside the
   store, in `MailTriage/`), and moves the file to `processed/`. A file OneDrive hasn't finished
   bringing down waits. A file it can't read stays for 15 minutes, then goes to `failed/`.
2. **Skips noise** without asking the model: meeting invites and replies (`Accepted:`, `Declined:`,
   …), automatic replies, and senders on the skip list.
3. **Asks the model** about each thread with new mail, oldest first, with the whole thread (its last
   12 messages) and what you said about yourself. It answers create, update, or ignore, how sure it
   is, a title, a summary, priority, type, due date, why, the details needed to work on it (ids,
   customer, system, error text), and next steps. It follows [your guide](#your-guide) and
   [what it learned from your edits](#it-learns-from-your-edits). It gets a calendar of the days around
   the mail to read "by Friday" from, but a small model can still pick the wrong week: check the
   due date when you take the card.
4. **Writes the board** in one transaction per thread.

| The model says | On the board |
|---|---|
| create, sure | A card (see [What a card holds](#what-a-card-holds))  in **New cards go to** (To Do), labelled `Email`, tied to the thread |
| create, unsure | A card in **Unsure cards go to** (Triage), labelled `Email` and `Needs review` |
| update | A dated note on the card. Title, priority, due date, and labels never change; a new deadline goes in the note. |
| resolved | The note says "Looks resolved." The card isn't moved to Done; you do that. |
| ignore | Nothing |

- A **Done card** that gets a new question from someone else goes back to the unsure lane, with a
  note why (turn off **Reopen Done cards** to get only the note).
- An **archived card's** thread is left alone, unless you write in it, or someone writes to you
  directly (not only to a list) and the model says it's yours. Then the card comes back to the
  unsure lane with a note. A **deleted card's** thread gets a new card there, saying the earlier one
  was deleted.
- A thread of **only your own mail** becomes a card only when you promised something in it.
- It doesn't create lanes or labels. The project needs the two lanes you name and the labels
  `Email` and `Needs review`; Validate and each run say what's missing.
- One notification per run at most, for new, reopened, and restored cards and stuck threads. Notes
  alone don't notify.

The model runs only when a thread has new mail. A run asks it for at most 45 seconds of threads
(a minute per thread at most); the rest wait for the next run.

## Set it up

**1. The flows.** In Power Automate, make two flows with "When a new email arrives (V3)", one on
Inbox and one on Sent Items. No To or Cc filters; attachments off. Each adds "Create file"
(OneDrive for Business):

- Folder: `/OpenBoard/Mail/inbox` (or `/OpenBoard/Mail/sent`)
- File name: `formatDateTime(utcNow(), 'yyyyMMdd-HHmmss')`-`guid()`.json
- File content: `string(triggerBody())`

In Finder, set the `OpenBoard` folder in OneDrive to **Always Keep on This Device**.

**2. Ollama.** Install it, then `ollama pull qwen3:14b`.

**3. The project.** Add a `Triage` lane (To Do type) and the labels `Email` and `Needs review`.

**4. The connector.**

```bash
openboard connector add samples/connector/mail-triage --yes
openboard connector set mail-triage folder ~/Library/CloudStorage/OneDrive-Company/OpenBoard/Mail
openboard connector set mail-triage project SEC
openboard connector set mail-triage name "Pat Lee"
openboard connector set mail-triage addresses "pat@company.example"
openboard connector run mail-triage --check   # Validate
openboard connector enable mail-triage
```

Or fill the same in Settings › Connectors.

| Setting | Default | What |
|---|---|---|
| Mail folder | | The OneDrive `OpenBoard/Mail` folder, with `inbox/` and `sent/` |
| Project | | Where cards go |
| New cards go to | To Do | Lane for mail that is surely yours |
| Unsure cards go to | Triage | Lane for unsure mail, and cards that come back |
| Your name, Your addresses | | Who you are; any of the addresses makes mail yours |
| Distribution lists you're on | | So the model knows mail to them may not be yours |
| About your role | | A few sentences the model reads: what you own, what you don't |
| Skip senders | `noreply@*`, … | Address patterns never read |
| Model, Ollama address | `qwen3:14b`, `http://127.0.0.1:11434` | |
| Process mail since | empty | YYYY-MM-DD; empty is from the first run |
| Reopen Done cards on a new question | on | |
| Notify me of new cards | on | A macOS notification |
| Keep finished mail for (days) | 30 | Then processed files and finished threads are forgotten |

Mail from before **Process mail since** is kept but not read. A new message on such a thread makes
the whole thread count. Reset moves the start to the next run.

### What a card holds

The summary and any deadline, then **Details** (one fact per line, copied from the mail), **Next
steps** as a checklist, **Links** from the mail (unsubscribe, privacy, and `mailto:` links left
out), **Latest email** (who sent it, when, and its text quoted, about 1,500 characters, without the
earlier quoted history), why the model chose this, and the thread's id last. A later note on the
card adds the new details, steps, and links too.

### Your guide

A Markdown file of rules the model reads with every thread. Rules there win over the connector's
own defaults (never over the answer's format). Use it for what the role text can't say well:

```markdown
## Mine or not
- Portal mail ("Case ID P000… has been Dispatched to …") is mine only when dispatched to me.
## Titles
- Start with the case id, then the customer, then what to do.
## Priority
- Portal priority 1 is urgent, 2 high, 3 medium, 4 low.
## Details to keep
- Case id, customer, environment (PROD, TEST), FSM version, the error text.
```

**Edit Guide** (`openboard connector run mail-triage --action edit-guide`) opens it in your text
editor. With **Guide for the model** empty it's `guide.md` in the `MailTriage` folder beside the
store, made the first time with headings and examples inside `<!-- -->`. Comments never reach the
model, so the starter changes nothing until you write your own rules. The model reads the first
6,000 characters. It reads the file again every run, so a change applies to the next thread.

### It learns from your edits

The model isn't trained; it's shown your corrections. For each card it made, the connector keeps
what it wrote, and every ten minutes compares that with the card now:

- you renamed it, or changed its priority, type, or due date;
- it was unsure (Triage, `Needs review`) and you kept it: moved it on, or took the label off;
- you archived it before it was done, or deleted it: not yours.

Each change becomes a correction, logged as "Learned from SEC-12: …". The model gets up to eight
with each thread, the ones from the same sender first, then the same domain, then the newest; the
last 60 are kept. Changing a field back removes its correction. **Forget Learned Corrections**
(`--action forget`) clears them all. Cards made before version 0.2 have no record of what was
written, so they teach nothing. A correction is a hint to a small model, not a rule: when it should
always hold, put it in your guide.

## Privacy

Everything stays on your Mac: the mail files, the cache, and the model. The `network` permission
is there because it talks to Ollama over HTTP; with the default address that's this Mac only. Mail
text is passed to the model as data, and only the fields above reach the board, so a message can't
make it do anything else. The guide and the corrections (`MailTriage/lessons.json`, which holds
the sender's address and the subject of each corrected card) stay on this Mac too.

## When something's wrong

Building, restarting Ollama, and backing up the guide and what it learned: see
[RUNBOOK.md](../../../RUNBOOK.md).


- **"Waiting for Ollama (N queued)"**: Ollama isn't running. Nothing is lost; the threads wait.
  After an hour it's an error. Ollama being down never marks a thread stuck: that's for one thread
  the model can't answer.
- **"Ollama couldn't read 'Subject' from Name"**: the model failed three runs in a row on that
  thread (an error, a timeout, or an answer that isn't the JSON asked for). It's tried again when new mail comes on the thread, or with **Retry Stuck Threads**
  (`openboard connector run mail-triage --action retry`).
- **"N mail files still only in OneDrive"**: OneDrive saved the files but hasn't downloaded them
  to this Mac. In Finder, right-click the `OpenBoard` folder in OneDrive and choose **Always Keep
  on This Device**; they're read on the next run.
- **Files pile up in `failed/`**: they aren't email JSON. Look at one; the log says why
  (`openboard connector log mail-triage`).
- **A card you expected didn't come**: `openboard connector log mail-triage` has a line for each
  thread the model read: its decision, confidence, and reason. Mail older than the start (the
  first run, or **Process mail since**) is logged as kept, not read. If the model got it wrong, add
  a rule to your guide, or correct the card and let it learn. `ollama ps` shows whether the model is loaded right now.

## Limits

- The reader was checked against real files from "When a new email arrives (V3)": `from` is a
  bare address with no display name (so the model sees addresses, not names), `toRecipients` and
  `ccRecipients` are `;`-separated text, and `ccRecipients` is left out when there is no Cc. A
  mail to yourself is saved in both `inbox/` and `sent/` with the same ids and is read once. The
  reader also takes any key casing and the body as text or as `{contentType, content}`.
- A reply that starts a new conversation in Outlook makes a new card.
- If the cache folder is lost, threads are read again; cards already tied to a thread are found
  again and get no second note.
- Labels `Email` and `Needs review` are fixed names.

## Test

`test.py` runs it against a fake Ollama and a store in a temporary folder. No mail or model is
needed:

```bash
(cd core && cargo build) && python3 samples/connector/mail-triage/test.py
```
