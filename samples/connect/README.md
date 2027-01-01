# OpenBoard Connect

Experimental standalone MCP server for [#312](https://github.com/igorsyrbu/openboard/issues/312).
It runs the Rust store locally and serves stateless Streamable HTTP on
127.0.0.1:8787. The desktop app can be closed. No hosted OpenBoard service,
Cloudflare account or changes to app settings are needed.

**Use a disposable sample board for evaluation.** Opening a store can migrate
it, and writes are real. This experiment has not had a security review or a
live test with a cloud agent.

## Run the local checks

From the repository root with Rust 1.91+ and Node 20+ (Windows users should
append .exe to both executable names):

```sh
cd core
cargo build --locked --bin openboard
cd ../samples/connect
cargo build --locked
cargo test --locked
node test.mjs ../../core/target/debug/openboard target/debug/openboard-connect
```

The last command imports the sample export into a temporary store, pairs
clients over HTTP, exercises the tools and checks writes with the CLI.
It needs port 8787 free. Stop any public tunnel to that port before testing.

## Try a remote client

1. Prepare a fresh sample store. From the same directory on Windows:

   ```powershell
   $db = New-TemporaryFile
   ../../core/target/debug/openboard.exe --store $db.FullName import ../sample-data.json
   ```

   On macOS or Linux use `db=$(mktemp)` followed by
   `../../core/target/debug/openboard --store "$db" import ../sample-data.json`.

2. Choose a dedicated HTTPS origin you control. Get the **exact** redirect
   URI from the client. The following is an example for Claude. Confirm the
   callback with your client before pairing. Replace the example hostname.

   ```powershell
   ./target/debug/openboard-connect.exe $db.FullName https://device.example.ts.net https://claude.ai/api/mcp/auth_callback
   ```

   On macOS or Linux use `./target/debug/openboard-connect "$db"` with the
   same two URL arguments. The origin has no trailing slash. For local tests
   the origin can be http://127.0.0.1:8787 and a fixed loopback callback is
   allowed. One callback per process. No wildcards, query or fragment.

3. Only if you want a public endpoint, forward the entire origin to the
   loopback port. For example, with [Tailscale Funnel](https://tailscale.com/docs/reference/tailscale-cli/funnel)
   configured for your device, run `tailscale funnel 8787` in another
   terminal. Verify the printed HTTPS origin matches exactly. This makes
   the endpoint public. Keep TLS termination on a trusted machine and disable
   request body and authorization header logging. Stop the foreground tunnel
   before reusing the port.

4. Add `https://device.example.ts.net/mcp` to your client's remote connectors.
   Use OAuth with public client ID `connect` and no client secret. The
   registration endpoint also accepts that one fixed redirect for a public
   client. The client must send state, S256 PKCE and the exact MCP resource
   URL at authorization and token exchange. Scope is `board`.

5. In the companion terminal type `pair OB` to start with read access.
   For a separate agent, `pair OB:write WEB` permits changes to OB and reads
   of WEB. Check the printed callback and projects. Enter the single-use
   secret only on your own HTTPS approval page for a login you initiated.
   Never put it in a prompt, repository or connection URL. It expires in
   five minutes. Access lasts one hour. Pair again to renew.

6. Try asking the agent to list open tasks in OB. With a write grant it can
   create a high-priority item, claim it, append a PR URL and set its status
   to done. The agent needs its own repository access to implement code or
   open a PR. Connect grants no shell, file or repository tools.

## Controls and limits

- Type `list` to see grant IDs, `revoke ID` to invalidate one, or `stop`
  to exit. Closing stdin also stops the process. Grants live only in memory.
  Revocation blocks subsequent calls. It cannot undo committed edits or erase
  data already returned. Release active claims before disconnecting or clear
  them in OpenBoard afterward.
- Access follows the project ID through key changes. Read tools are
  `list_projects`, `list_tasks` and `get_task`. The last includes notes.
  Titles and notes can contain sensitive content or instructions. The client
  receives that content. Attachments, claim keys and history are excluded.
- Writes are limited to `create_task`, `claim_task`, `release_task`,
  `append_notes` and `set_status`. Creation and setting priority are separate
  store operations. Check the board before retrying a failed write.
- Tool activity goes to stderr with time, grant ID, tool and outcome.
  Task history uses a grant-specific actor. There is no persistent access
  log or refresh token. The computer must be awake and connected.
- No bundled tunnel, rate limiting, background service or native UI. Client
  compatibility depends on the OAuth flow above. A live Funnel and cloud
  client test is still needed.
