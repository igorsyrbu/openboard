use crate::{App, Grant, Shared};
use axum::{
    Json,
    extract::State,
    http::{HeaderMap, StatusCode},
    response::{IntoResponse, Response},
};
use openboard_core::{Priority, TaskItem, TaskStatus};
use serde_json::{Value, json};
use std::time::SystemTime;

pub async fn handle(
    State(s): State<Shared>,
    headers: HeaderMap,
    Json(request): Json<Value>,
) -> Response {
    tokio::task::spawn_blocking(move || {
        let mut a = s.lock().unwrap();
        if headers
            .get("origin")
            .is_some_and(|v| v != a.origin.as_str())
        {
            return StatusCode::FORBIDDEN.into_response();
        }
        a.auth.expire();
        let token = headers
            .get("authorization")
            .and_then(|v| v.to_str().ok())
            .and_then(|v| v.strip_prefix("Bearer "));
        let Some((_, grant)) = token.and_then(|t| a.auth.access.get(t)) else {
            return (
                StatusCode::UNAUTHORIZED,
                [(
                    "WWW-Authenticate",
                    format!(
                        "Bearer resource_metadata=\"{}/.well-known/oauth-protected-resource/mcp\"",
                        a.origin
                    ),
                )],
            )
                .into_response();
        };
        rpc(&a, grant, request)
    })
    .await
    .unwrap_or_else(|_| StatusCode::INTERNAL_SERVER_ERROR.into_response())
}

fn rpc(a: &App, g: &Grant, q: Value) -> Response {
    let id = &q["id"];
    let error = |code: i32, message: &str| {
        Json(json!({"jsonrpc":"2.0","id":id,"error":{"code":code,"message":message}}))
            .into_response()
    };
    if q["jsonrpc"] != "2.0" || !q["method"].is_string() {
        return error(-32600, "Invalid request");
    }
    if q.get("id").is_none() {
        return StatusCode::ACCEPTED.into_response();
    }
    if !id.is_string() && !id.is_number() {
        return error(-32600, "Invalid id");
    }
    let params = &q["params"];
    let result = match q["method"].as_str().unwrap() {
        "initialize" => json!({"protocolVersion":match params["protocolVersion"].as_str(){
            Some("2025-03-26")=>"2025-03-26",Some("2025-11-25")=>"2025-11-25",_=>"2025-06-18"},
            "capabilities":{"tools":{}},"serverInfo":{"name":"openboard-connect","version":env!("CARGO_PKG_VERSION")}}),
        "ping" => json!({}),
        "tools/list" => json!({"tools":tools(g)}),
        "tools/call" => {
            let tool = tools(g).into_iter().find(|t| t["name"] == params["name"]);
            let Some(tool) = tool else {
                return error(-32602, "Tool unavailable");
            };
            let name = tool["name"].as_str().unwrap();
            let args = params.get("arguments").cloned().unwrap_or(json!({}));
            let result = execute(a, g, name, &tool["inputSchema"], &args);
            eprintln!(
                "unix={} grant={} tool={} ok={}",
                SystemTime::now()
                    .duration_since(SystemTime::UNIX_EPOCH)
                    .unwrap_or_default()
                    .as_secs(),
                g.id,
                name,
                result.is_some()
            );
            let failed = result.is_none();
            let text = result.map_or_else(
                || "Denied, invalid arguments or store error".to_owned(),
                |v| v.to_string(),
            );
            json!({"isError":failed,"content":[{"type":"text","text":text}]})
        }
        _ => return error(-32601, "Method not found"),
    };
    Json(json!({"jsonrpc":"2.0","id":id,"result":result})).into_response()
}

fn tools(g: &Grant) -> Vec<Value> {
    let mut tools = vec![];
    let mut add = |name: &str, description: &str, fields: &[&str], write: bool| {
        if write && !g.projects.values().any(|w| *w) {
            return;
        }
        let mut properties = json!({});
        for key in fields {
            properties[*key] = match *key {
                "status" => json!({"type":"string","enum":["backlog","todo","doing","done"]}),
                "priority" => {
                    json!({"type":"string","enum":["none","low","medium","high","urgent"]})
                }
                _ => json!({"type":"string","minLength":1}),
            };
        }
        let required: Vec<_> = fields.iter().filter(|k| **k != "priority").collect();
        tools.push(json!({"name":name,"description":description,"annotations":{"readOnlyHint":!write},
            "inputSchema":{"type":"object","properties":properties,"required":required,"additionalProperties":false}}));
    };
    add(
        "list_projects",
        "List accessible project keys and permissions",
        &[],
        false,
    );
    add(
        "list_tasks",
        "List open tasks with due dates and priorities",
        &["project"],
        false,
    );
    add(
        "get_task",
        "Read one task including notes by ID, e.g. OB-1",
        &["id"],
        false,
    );
    add(
        "create_task",
        "Create a to-do task",
        &["project", "title", "priority"],
        true,
    );
    add(
        "claim_task",
        "Claim an item for this grant and start work",
        &["id"],
        true,
    );
    add("release_task", "Release this grant's claim", &["id"], true);
    add(
        "set_status",
        "Move a task to the first matching lane",
        &["id", "status"],
        true,
    );
    add(
        "append_notes",
        "Append a progress note or PR URL",
        &["id", "text"],
        true,
    );
    tools
}

fn summary(key: &str, t: &TaskItem) -> Value {
    json!({"id":format!("{key}-{}",t.number),"title":t.title,"due":t.due_date,"priority":t.priority,"status":t.status,"agent":t.agent})
}

fn execute(a: &App, g: &Grant, name: &str, schema: &Value, args: &Value) -> Option<Value> {
    for (k, v) in args.as_object()? {
        let field = schema["properties"].get(k)?;
        if v.as_str()?.trim().is_empty()
            || field["enum"]
                .as_array()
                .is_some_and(|values| !values.contains(v))
        {
            return None;
        }
    }
    for k in schema["required"].as_array()? {
        args.get(k.as_str()?)?;
    }
    let store = &a.store;
    let projects = store.projects(false).ok()?;
    let mut allowed = projects.iter().filter(|p| g.projects.contains_key(&p.id));
    if name == "list_projects" {
        return Some(Value::Array(
            allowed
                .map(|p| json!({"key":p.key,"name":p.name,"write":g.projects[&p.id]}))
                .collect(),
        ));
    }
    let key = match args.get("project") {
        Some(k) => k.as_str()?,
        None => args["id"].as_str()?.rsplit_once('-')?.0,
    };
    let p = allowed.find(|p| p.key == key)?;
    let actor = format!("connect-{}", g.id);
    if name == "list_tasks" {
        return Some(Value::Array(
            store
                .tasks(p.id.clone())
                .ok()?
                .iter()
                .filter(|t| t.status != TaskStatus::Done)
                .map(|t| summary(key, t))
                .collect(),
        ));
    }
    if name != "get_task" && !g.projects[&p.id] {
        return None;
    }
    store.set_actor(actor.clone());
    if name == "create_task" {
        let lane = store
            .lanes(p.id.clone())
            .ok()?
            .into_iter()
            .find(|l| l.status == TaskStatus::Todo)?;
        let priority: Priority =
            serde_json::from_value(args.get("priority").cloned().unwrap_or(json!("none"))).ok()?;
        let t = store
            .create_task_with_priority(lane.id, args["title"].as_str()?.to_owned(), false, priority)
            .ok()?;
        return Some(summary(key, &t));
    }
    let t = store
        .tasks(p.id.clone())
        .ok()?
        .into_iter()
        .find(|t| args["id"] == format!("{key}-{}", t.number))?;
    if name == "get_task" {
        let mut v = summary(key, &t);
        v["notes"] = json!(t.notes);
        return Some(v);
    }
    let mut claims = g.claims.lock().ok()?;
    let claim = claims.get(&t.id).cloned();
    let updated = match name {
        "claim_task" => store.claim_task(t.id, actor, claim, false),
        "release_task" if claim.is_some() => store.release_task(t.id, Some(actor), claim),
        "set_status" => store.set_task_status_for_claim(
            t.id,
            serde_json::from_value(args["status"].clone()).ok()?,
            &actor,
            claim.as_deref(),
        ),
        "append_notes" => store.append_task_notes_for_claim(
            t.id,
            args["text"].as_str()?,
            &actor,
            claim.as_deref(),
        ),
        _ => return None,
    }
    .ok()?;
    if name == "claim_task" {
        claims.insert(updated.id.clone(), updated.agent_claim.clone());
    } else if updated.agent_claim.is_empty() {
        claims.remove(&updated.id);
    }
    Some(summary(key, &updated))
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::ProjectStore;
    use std::{
        collections::HashMap,
        sync::{Arc, Mutex},
    };

    #[test]
    fn append_notes_and_status_enforce_claims_and_preserve_concurrent_notes() {
        let dir = tempfile::tempdir().unwrap();
        let db = dir.path().join("sample.sqlite");
        let store = ProjectStore::open(db.to_str().unwrap().to_owned()).unwrap();
        let project = store.create_project("Alpha".to_owned()).unwrap();
        let lane = store.lanes(project.id.clone()).unwrap()[1].clone();
        let task = store
            .create_task(lane.id, "Shared task".to_owned(), false)
            .unwrap();
        let mut updated = task.clone();
        updated.notes = "Initial note".to_owned();
        store.update_task(updated).unwrap();

        // Another agent claims the task: connect writes must be refused without ending its claim.
        let other = store
            .claim_task(task.id.clone(), "other-agent".to_owned(), None, false)
            .unwrap();
        let app = App {
            origin: "https://example.org".to_owned(),
            callback: "https://example.org/cb".to_owned(),
            store: Arc::clone(&store),
            auth: Default::default(),
        };
        let grant = Grant {
            id: "grant1".to_owned(),
            projects: HashMap::from([(project.id.clone(), true)]),
            claims: Mutex::default(),
        };
        let id = format!("{}-{}", project.key, task.number);
        let status_schema = tools(&grant)
            .into_iter()
            .find(|t| t["name"] == "set_status")
            .unwrap()["inputSchema"]
            .clone();
        let append_schema = tools(&grant)
            .into_iter()
            .find(|t| t["name"] == "append_notes")
            .unwrap()["inputSchema"]
            .clone();
        assert!(
            execute(
                &app,
                &grant,
                "set_status",
                &status_schema,
                &json!({"id": id, "status": "done"})
            )
            .is_none()
        );
        assert!(
            execute(
                &app,
                &grant,
                "append_notes",
                &append_schema,
                &json!({"id": id, "text": "Should fail"})
            )
            .is_none()
        );
        // The other agent still holds the claim and the task is not Done.
        let after_refused = store
            .tasks(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|t| t.id == task.id)
            .unwrap();
        assert_eq!(after_refused.agent, "other-agent");
        assert_eq!(after_refused.agent_claim, other.agent_claim);
        assert_ne!(after_refused.status, TaskStatus::Done);

        // Once released and claimed by this grant, transactional append preserves prior notes.
        store
            .release_task(
                task.id.clone(),
                Some("other-agent".to_owned()),
                Some(other.agent_claim),
            )
            .unwrap();
        let claim_schema = tools(&grant)
            .into_iter()
            .find(|t| t["name"] == "claim_task")
            .unwrap()["inputSchema"]
            .clone();
        assert!(
            execute(
                &app,
                &grant,
                "claim_task",
                &claim_schema,
                &json!({"id": id})
            )
            .is_some()
        );
        // Simulate a concurrent edit made by the desktop app / CLI before append_notes runs.
        let mut live = store
            .tasks(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|t| t.id == task.id)
            .unwrap();
        live.notes = "Initial note\n\nConcurrent local edit".to_owned();
        store.update_task(live).unwrap();

        assert!(
            execute(
                &app,
                &grant,
                "append_notes",
                &append_schema,
                &json!({"id": id, "text": "Remote follow-up"})
            )
            .is_some()
        );
        let final_task = store
            .tasks(project.id.clone())
            .unwrap()
            .into_iter()
            .find(|t| t.id == task.id)
            .unwrap();
        assert_eq!(
            final_task.notes,
            "Initial note\n\nConcurrent local edit\n\nRemote follow-up"
        );

        // Creating a task with priority persists it atomically in one transaction.
        let create_schema = tools(&grant)
            .into_iter()
            .find(|t| t["name"] == "create_task")
            .unwrap()["inputSchema"]
            .clone();
        let created = execute(
            &app,
            &grant,
            "create_task",
            &create_schema,
            &json!({"project": project.key, "title": "Atomic priority", "priority": "high"}),
        )
        .unwrap();
        assert_eq!(created["priority"], "high");
        let saved_created = store
            .tasks(project.id)
            .unwrap()
            .into_iter()
            .find(|t| format!("{}-{}", project.key, t.number) == created["id"])
            .unwrap();
        assert_eq!(saved_created.priority, Priority::High);
    }
}
