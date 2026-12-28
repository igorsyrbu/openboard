//! A single-session, loopback-only experiment. See README.md before running.
use serde_json::{Value, json};
use std::io::{BufRead, BufReader, Write};
use std::net::{TcpListener, TcpStream};
use std::process::{Command, Stdio};
use std::thread;
use tungstenite::{Message, WebSocket};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error + Send + Sync>>;

fn call(id: u64, name: &str, arguments: Value) -> Value {
    json!({"jsonrpc":"2.0", "id":id, "method":"tools/call", "params":{
        "name":name, "arguments":arguments
    }})
}

// Only accept the exact request shape the sample grant covers. Never forward raw frames.
fn dispatch(request: Value, mut invoke: impl FnMut(Value) -> Result<Value>) -> Result<Value> {
    let id = request["id"]
        .as_u64()
        .ok_or("expected numeric request id")?;
    let allowed = call(id, "list_tasks", json!({"project":"OB"}));
    if request != allowed {
        return Ok(json!({"jsonrpc":"2.0", "id":id, "error":{"code":-32602,"message":"Denied"}}));
    }
    let reply = invoke(allowed)?;
    if reply["id"] != id || reply["result"]["isError"] != false {
        return Err("list_tasks failed".into());
    }
    let content = &reply["result"]["content"][0]["text"];
    let mut tasks: Vec<Value> = serde_json::from_str(content.as_str().ok_or("missing task list")?)?;
    for task in &mut tasks {
        let fields = task.as_object_mut().ok_or("invalid task")?;
        let number = fields
            .get("id")
            .and_then(Value::as_str)
            .and_then(|key| key.strip_prefix("OB-"))
            .and_then(|n| n.parse::<u64>().ok());
        if number.is_none()
            || !fields.get("title").is_some_and(Value::is_string)
            || !fields
                .get("due")
                .is_some_and(|v| v.is_null() || v.is_string())
        {
            return Err("unexpected task or project".into());
        }
        fields.retain(|key, _| matches!(key.as_str(), "id" | "title" | "due"));
    }
    Ok(json!({"jsonrpc":"2.0","id":id,"result":{"content":[
        {"type":"text", "text":serde_json::to_string(&tasks)?}
    ]}}))
}

fn exchange(input: &mut impl Write, output: &mut impl BufRead, request: Value) -> Result<Value> {
    writeln!(input, "{request}")?;
    input.flush()?;
    let mut line = String::new();
    output.read_line(&mut line)?;
    Ok(serde_json::from_str(&line)?)
}

fn connect(
    mut socket: WebSocket<TcpStream>,
    mut input: impl Write,
    mut output: impl BufRead,
) -> Result<()> {
    let init = exchange(
        &mut input,
        &mut output,
        json!({
            "jsonrpc":"2.0","id":0,"method":"initialize","params":{
                "protocolVersion":"2025-06-18","capabilities":{},
                "clientInfo":{"name":"connect-demo","version":env!("CARGO_PKG_VERSION")}
            }
        }),
    )?;
    if !init["result"]["capabilities"]["tools"].is_object() {
        return Err("expected an MCP tools server".into());
    }
    writeln!(
        input,
        "{}",
        json!({"jsonrpc":"2.0","method":"notifications/initialized"})
    )?;
    loop {
        match socket.read()? {
            Message::Close(_) => return Ok(socket.flush()?),
            Message::Text(text) => {
                let response = dispatch(serde_json::from_str(&text)?, |request| {
                    exchange(&mut input, &mut output, request)
                })?;
                socket.send(Message::text(response.to_string()))?;
            }
            _ => return Err("unexpected frame".into()),
        }
    }
}

fn relay(stream: TcpStream) -> Result<()> {
    let mut socket = tungstenite::accept(stream)?;
    for request in [
        call(1, "list_tasks", json!({"project":"OB"})),
        call(2, "list_tasks", json!({"project":"WEB"})),
        call(
            3,
            "create_task",
            json!({"project":"OB","title":"Refuse this"}),
        ),
    ] {
        socket.send(Message::text(request.to_string()))?;
        let reply: Value = serde_json::from_str(socket.read()?.to_text()?)?;
        assert_eq!(reply["id"], request["id"]);
        if request["id"] == 1 {
            let tasks: Vec<Value> = serde_json::from_str(
                reply["result"]["content"][0]["text"]
                    .as_str()
                    .ok_or("read failed")?,
            )?;
            assert!(!tasks.is_empty());
            println!(
                "Received {} open OB tasks. First task: {}",
                tasks.len(),
                tasks[0]
            );
        } else {
            assert_eq!(reply["error"]["message"], "Denied");
            println!("Denied {}", request["params"]);
        }
    }
    socket.close(None)?;
    assert!(matches!(socket.read()?, Message::Close(_)));
    Ok(())
}

fn main() -> Result<()> {
    let executable = std::env::args_os()
        .nth(1)
        .unwrap_or_else(|| "openboard".into());
    let dir = tempfile::tempdir()?;
    let store = dir.path().join("sample.sqlite");
    std::fs::File::create_new(&store)?;
    let command = || {
        let mut cmd = Command::new(&executable);
        cmd.arg("--store").arg(&store);
        cmd
    };
    let sample = dir.path().join("sample.json");
    std::fs::write(&sample, include_bytes!("../../sample-data.json"))?;
    if !command()
        .arg("import")
        .arg(sample)
        .stdout(Stdio::null())
        .status()?
        .success()
    {
        return Err("sample import failed".into());
    }

    let listener = TcpListener::bind("127.0.0.1:0")?;
    let address = listener.local_addr()?;
    let outbound = TcpStream::connect(address)?;
    let (inbound, peer) = listener.accept()?;
    drop(listener);
    if peer != outbound.local_addr()? {
        return Err("unexpected loopback peer".into());
    }
    let server = thread::spawn(move || relay(inbound));
    let (socket, _) = tungstenite::client(format!("ws://{address}/"), outbound)?;
    let mut child = command()
        .arg("mcp")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()?;
    let result = connect(
        socket,
        child.stdin.take().unwrap(),
        BufReader::new(child.stdout.take().unwrap()),
    );
    let status = child.wait()?;
    result?;
    server.join().map_err(|_| "relay checks failed")??;
    if !status.success() {
        return Err("MCP process failed".into());
    }
    Ok(())
}

#[test]
fn limits_result_fields_and_rejects_mixed_projects() {
    let read = |tasks: Value| {
        dispatch(call(1, "list_tasks", json!({"project":"OB"})), |_| {
            Ok(json!({"id":1,"result":{"isError":false,"content":[{"text":tasks.to_string()}]}}))
        })
    };
    let task = json!({"id":"OB-1","title":"Example","due":null,"notes":"private"});
    let reply = read(json!([task])).unwrap();
    let result: Value =
        serde_json::from_str(reply["result"]["content"][0]["text"].as_str().unwrap()).unwrap();
    assert_eq!(result, json!([{"id":"OB-1","title":"Example","due":null}]));
    assert!(read(json!([task,{"id":"WEB-1","title":"Other","due":null}])).is_err());
}

#[test]
fn rejects_ungranted_calls_before_stdio() {
    for request in [
        call(1, "list_tasks", json!({"project":"WEB"})),
        call(2, "list_tasks", json!({"project":"OB","archived":true})),
        call(3, "update_task", json!({"id":"OB-1","status":"done"})),
        json!({"id":4,"method":"tools/list"}),
    ] {
        let reply = dispatch(request, |_| panic!("reached local MCP")).unwrap();
        assert_eq!(reply["error"]["message"], "Denied");
    }
}
