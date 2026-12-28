# OpenBoard Connect experiment

Can a separate program answer a narrowly scoped request through the existing
OpenBoard MCP server? This example runs both ends of a WebSocket on one
computer. It uses the real CLI and a temporary copy of the sample board.
It leaves the desktop apps and their settings untouched.

## Run

Use Rust 1.91 or newer. From the repository root, build the CLI and run the
example against it. On Windows add `.exe` to the executable path.

```sh
cd core
cargo build --bin openboard
cd ../samples/connect
cargo test --locked
cargo run --locked -- ../../core/target/debug/openboard
```

If a current `openboard` is on your PATH, use `cargo run --locked` here.
The CLI must support both `import` and `mcp`. Older builds without `import`
will stop during setup.

The binary embeds [the sample export](../sample-data.json). It creates a
fresh SQLite file and passes its path with `--store` to both CLI processes.
The mock relay accepts one connection from the companion on 127.0.0.1 and
closes its listener. The companion initializes an MCP session over stdio.

| Request from the mock relay | Expected result |
| --- | --- |
| List open OB tasks | Count and first task printed. Only ID, title and due date cross the socket. |
| List open WEB tasks | Denied before reaching the CLI |
| Create an OB task | Denied before reaching the CLI |

The program checks the replies, closes the session and removes the temporary
directory on normal exit. A failed check exits with an error.

## What remains open

This is a scripted loopback test. It has no public MCP endpoint, OAuth,
encryption or persistent grants. Keep it on loopback. A phone cannot connect
to it. The sample uses a fixed project key and an exact request allowlist.
Real grants would need stable project identities across renames and key reuse.

Before testing with real boards, [the proposal](https://github.com/igorsyrbu/openboard/issues/312)
needs a decision on who operates the relay and how the companion verifies
each client's identity and permissions. A relay terminating TLS can read
requests and results, including task titles. A connection URL alone must
never authorize calls. Revocation and disconnect should take effect locally,
and offline requests should fail without being replayed later.
