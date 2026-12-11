//! What agents use: the `openboard` command and its MCP server (`openboard mcp`) both call `call`
//! with a tool name and JSON arguments, and get JSON back. Everything goes through `ProjectStore`, so
//! agents follow the same rules as the app and every edit lands in the task's history.
//!
//! Agents name things the way people see them: projects by key (`WEB`), tasks by id (`WEB-12`), lanes
//! by name or status ("In Progress", "doing"), labels and modules by name.

use std::collections::HashSet;
use std::sync::Arc;

use serde_json::{Map, Value, json};

use crate::error::CoreError;
use crate::model::{
    AgentSession, ItemLink, Lane, LinkKind, Module, Priority, Project, TaskItem, TaskKind, TaskLabel, TaskStatus,
    normalize_agent,
};
use crate::store::ProjectStore;

const AGENTS_MD: &str = include_str!("../../AGENTS.md");
/// Where the guide ends in `AGENTS.md`; what follows is for people and agents changing OpenBoard's code.
const GUIDE_END: &str = "<!-- The app's built-in guide";

/// The guide for agents, shown by `openboard help` and sent to MCP clients when they connect: the
/// first part of `AGENTS.md`, up to its marker line.
pub fn guide() -> &'static str {
    AGENTS_MD.split(GUIDE_END).next().unwrap_or(AGENTS_MD).trim_end()
}

/// One tool: its name, what it does, and its JSON Schema, for `tools/list`.
pub struct Tool {
    pub name: &'static str,
    pub description: &'static str,
    pub schema: fn() -> Value,
}

/// The tools MCP clients see. Deleting is left out on purpose: agents archive, which the user can undo
/// in the app. The command has `delete` with `--yes`.
pub const TOOLS: &[Tool] = &[
    Tool {
        name: "list_projects",
        description: "List the projects with their keys (WEB in WEB-12), task counts, lanes, labels, and modules.",
        schema: || json!({ "type": "object", "properties": {} }),
    },
    Tool {
        name: "list_tasks",
        description: "List a project's work items, optionally only one status or lane, label, module, agent, or agent session. Done items are left out unless include_done is true.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "status": { "type": "string", "description": "Lane name or status: backlog, todo, doing, done" },
                    "label": { "type": "string" },
                    "module": { "type": "string" },
                    "agent": { "type": "string", "description": "Only items this agent holds or held last, like claude" },
                    "session": { "type": "string", "enum": ["working", "blocked", "idle"], "description": "Only items in this agent session (agent_session works too)" },
                    "parent": { "type": "string", "description": "Filter by parent task id, like WEB-12" },
                    "include_done": { "type": "boolean" },
                    "archived": { "type": "boolean", "description": "List the archived work items instead" },
                    "blocked": { "type": "boolean", "description": "List only open items blocked by an unfinished item" }
                },
                "required": ["project"]
            })
        },
    },
    Tool {
        name: "next_task",
        description: "Return the top open work item in To Do, ordered by priority (urgent first), earliest due date, and board position. Pass project to limit to one project, or omit to pick across all projects.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Optional project key, like WEB" },
                    "label": { "type": "string" },
                    "module": { "type": "string" }
                }
            })
        },
    },
    Tool {
        name: "get_task",
        description: "Get one work item by id (WEB-12), with its notes and its change history.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "search_tasks",
        description: "Search work items in every project. Every word must match the title, notes, id, labels, module, or project.",
        schema: || {
            json!({
                "type": "object",
                "properties": { "query": { "type": "string" }, "limit": { "type": "integer" } },
                "required": ["query"]
            })
        },
    },
    Tool {
        name: "create_task",
        description: "Create a work item. Lands in the first To Do lane unless status names another lane.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "title": { "type": "string" },
                    "notes": { "type": "string" },
                    "status": { "type": "string", "description": "Lane name or status: backlog, todo, doing, done" },
                    "priority": { "type": "string", "enum": ["none", "low", "medium", "high", "urgent"] },
                    "type": { "type": "string", "enum": ["task", "bug", "feature", "improvement"] },
                    "due": { "type": "string", "description": "YYYY-MM-DD" },
                    "labels": { "type": "array", "items": { "type": "string" } },
                    "module": { "type": "string" },
                    "parent": { "type": "string", "description": "Parent task id, like WEB-12" },
                    "top": { "type": "boolean", "description": "Put it at the top of the lane" }
                },
                "required": ["project", "title"]
            })
        },
    },
    Tool {
        name: "create_tasks",
        description: "Create multiple work items in one project in a single call. Each entry accepts the same fields as create_task (title, notes, status, priority, type, due, labels, module, top).",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "tasks": {
                        "type": "array",
                        "items": {
                            "type": "object",
                            "properties": {
                                "title": { "type": "string" },
                                "notes": { "type": "string" },
                                "status": { "type": "string" },
                                "priority": { "type": "string", "enum": ["none", "low", "medium", "high", "urgent"] },
                                "type": { "type": "string", "enum": ["task", "bug", "feature", "improvement"] },
                                "due": { "type": "string" },
                                "labels": { "type": "array", "items": { "type": "string" } },
                                "module": { "type": "string" },
                                "top": { "type": "boolean" }
                            },
                            "required": ["title"]
                        }
                    }
                },
                "required": ["project", "tasks"]
            })
        },
    },
    Tool {
        name: "create_label",
        description: "Create a label in a project (default color: blue). Returns the label if created.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "name": { "type": "string" },
                    "color": { "type": "string", "description": "Palette color name or hex, e.g. blue, red, green, purple" }
                },
                "required": ["project", "name"]
            })
        },
    },
    Tool {
        name: "create_module",
        description: "Create a module in a project.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "name": { "type": "string" },
                    "description": { "type": "string" }
                },
                "required": ["project", "name"]
            })
        },
    },
    Tool {
        name: "update_task",
        description: "Change a work item. Only the fields given change. due or module set to an empty string clears them. labels replaces all labels; add_labels and remove_labels change some. append_notes adds a paragraph to the notes.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Task id, like WEB-12" },
                    "title": { "type": "string" },
                    "notes": { "type": "string" },
                    "append_notes": { "type": "string" },
                    "status": { "type": "string", "description": "Lane name or status: backlog, todo, doing, done" },
                    "priority": { "type": "string", "enum": ["none", "low", "medium", "high", "urgent"] },
                    "type": { "type": "string", "enum": ["task", "bug", "feature", "improvement"] },
                    "due": { "type": "string", "description": "YYYY-MM-DD, or empty to clear" },
                    "labels": { "type": "array", "items": { "type": "string" } },
                    "add_labels": { "type": "array", "items": { "type": "string" } },
                    "remove_labels": { "type": "array", "items": { "type": "string" } },
                    "module": { "type": "string", "description": "Module name, or empty to clear" },
                    "agent_session": { "type": "string", "enum": ["working", "blocked"], "description": "For an item you hold: blocked when you're stuck, working when you go on. Needs agent" },
                    "agent": { "type": "string", "description": "Your agent name, with agent_session" },
                    "claim": { "type": "string", "description": "The claim key claim_task gave you, with agent_session: refused for another agent's claim or another session's" },
                    "parent": { "type": "string", "description": "Parent task id, like WEB-12, or empty to clear" },
                    "commit": { "type": "string", "description": "Git commit hash or ref, or empty to clear" }
                },
                "required": ["id"]
            })
        },
    },
    Tool {
        name: "claim_task",
        description: "Claim a work item before working on it, so no other agent takes it: it moves to In Progress and holds your agent name. Refused while another agent holds it (working or blocked), unless force is true for a claim an agent left behind. Two sessions with the same name are kept apart: the answer's claim is a key for this session only. Keep it and pass it to release_task and to update_task with agent_session; passing it here again resumes your claim (back to working in In Progress), while a claim without it is refused like another agent's.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Task id, like WEB-12" },
                    "agent": { "type": "string", "description": "Your agent name, like claude or codex" },
                    "claim": { "type": "string", "description": "Your claim key from an earlier claim_task, to resume it; leave out for a new claim" },
                    "force": { "type": "boolean", "description": "Take it over from another agent" }
                },
                "required": ["id", "agent"]
            })
        },
    },
    Tool {
        name: "release_task",
        description: "Hand a work item back without finishing it, so another agent can claim it. It stays in its lane. Moving an item to done releases it too.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Task id, like WEB-12" },
                    "agent": { "type": "string", "description": "Your agent name: refused if another agent holds the item" },
                    "claim": { "type": "string", "description": "The claim key claim_task gave you: refused for another session's claim" }
                },
                "required": ["id", "agent", "claim"]
            })
        },
    },
    Tool {
        name: "archive_task",
        description: "Archive a work item: it leaves the board, lists, and search but is kept, with its history, until restored. Use this instead of deleting duplicates or dropped work.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "log_time",
        description: "Log time spent on a work item (e.g. duration '30m', '1h30m', '90s', or integer minutes).",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Task id, like WEB-12" },
                    "duration": { "type": "string", "description": "Duration such as 30m, 1h30m, 45s" },
                    "note": { "type": "string" }
                },
                "required": ["id", "duration"]
            })
        },
    },
    Tool {
        name: "list_time",
        description: "List logged time entries and total seconds for a work item.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "restore_task",
        description: "Bring an archived work item back to the board, in the lane it left.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "link_task",
        description: "Link a work item to another item (blocks, relates) or to an evidence URL or file path (evidence).",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Source task id, like WEB-12" },
                    "kind": { "type": "string", "enum": ["blocks", "relates", "evidence"] },
                    "target": { "type": "string", "description": "Target task id (for blocks/relates) or URL/path (for evidence)" }
                },
                "required": ["id", "kind", "target"]
            })
        },
    },
    Tool {
        name: "unlink_task",
        description: "Remove a link from a work item by its link id.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Task id, like WEB-12" },
                    "link_id": { "type": "string", "description": "Link id from get_task" }
                },
                "required": ["id", "link_id"]
            })
        },
    },
];

/// Runs one tool. `delete_task` is here too, for the command; MCP clients don't see it.
pub fn call(store: &Arc<ProjectStore>, tool: &str, args: &Value) -> Result<Value, CoreError> {
    let args = Args(args.as_object().cloned().unwrap_or_default());
    match tool {
        "list_projects" => list_projects(store),
        "list_tasks" => list_tasks(store, &args),
        "next_task" => next_task(store, &args),
        "get_task" => get_task(store, &args),
        "search_tasks" => search_tasks(store, &args),
        "create_task" => create_task(store, &args),
        "create_tasks" => create_tasks(store, &args),
        "create_label" => create_label(store, &args),
        "create_module" => create_module(store, &args),
        "update_task" => update_task(store, &args),
        "claim_task" => claim_task(store, &args),
        "release_task" => release_task(store, &args),
        "archive_task" => archive_task(store, &args),
        "restore_task" => restore_task(store, &args),
        "link_task" => link_task(store, &args),
        "unlink_task" => unlink_task(store, &args),
        "log_time" => log_time(store, &args),
        "list_time" => list_time(store, &args),
        "start_timer" => start_timer(store, &args),
        "stop_timer" => stop_timer(store, &args),
        "delete_task" => delete_task(store, &args),
        other => Err(CoreError::invalid(format!("Unknown tool '{other}'."))),
    }
}

struct Args(Map<String, Value>);

impl Args {
    fn text(&self, key: &str) -> Option<String> {
        match self.0.get(key)? {
            Value::String(text) => Some(text.clone()),
            Value::Null => Some(String::new()),
            other => Some(other.to_string()),
        }
    }

    fn required(&self, key: &str) -> Result<String, CoreError> {
        self.text(key)
            .filter(|text| !text.trim().is_empty())
            .ok_or_else(|| CoreError::invalid(format!("'{key}' is required.")))
    }

    /// A name given as a JSON string. Missing or null is `None`; any other type, or a blank string,
    /// is refused, so `agent: true` or `agent: ""` never stands for an agent.
    fn name(&self, key: &str) -> Result<Option<String>, CoreError> {
        match self.0.get(key) {
            None | Some(Value::Null) => Ok(None),
            Some(Value::String(text)) if !text.trim().is_empty() => Ok(Some(text.clone())),
            Some(_) => Err(CoreError::invalid(format!("'{key}' takes a name, like claude."))),
        }
    }

    fn flag(&self, key: &str) -> bool {
        self.0.get(key).and_then(Value::as_bool).unwrap_or(false)
    }

    fn list(&self, key: &str) -> Option<Vec<String>> {
        match self.0.get(key)? {
            Value::Array(items) => Some(items.iter().filter_map(|item| item.as_str().map(str::to_string)).collect()),
            Value::String(text) => {
                Some(text.split(',').map(|part| part.trim().to_string()).filter(|p| !p.is_empty()).collect())
            }
            _ => None,
        }
    }
}

/// A project with what's needed to read its tasks.
struct Context {
    project: Project,
    lanes: Vec<Lane>,
    labels: Vec<TaskLabel>,
    modules: Vec<Module>,
}

impl Context {
    fn load(store: &ProjectStore, project: Project) -> Result<Self, CoreError> {
        Ok(Context {
            lanes: store.lanes(project.id.clone())?,
            labels: store.labels(project.id.clone())?,
            modules: store.modules(project.id.clone())?,
            project,
        })
    }

    fn task_json(&self, task: &TaskItem, full: bool) -> Value {
        let lane = self.lanes.iter().find(|lane| lane.id == task.lane_id);
        let mut value = json!({
            "id": format!("{}-{}", self.project.key, task.number),
            "title": task.title,
            "status": lane.map(|lane| lane.status.as_str()).unwrap_or(task.status.as_str()),
            "lane": lane.map(|lane| lane.name.as_str()).unwrap_or(""),
            "type": task.kind.as_str(),
            "priority": task.priority.as_str(),
            "due": task.due_date,
            "labels": task.label_ids.iter()
                .filter_map(|id| self.labels.iter().find(|label| &label.id == id).map(|label| label.name.clone()))
                .collect::<Vec<_>>(),
            "module": task.module_id.as_ref()
                .and_then(|id| self.modules.iter().find(|module| &module.id == id).map(|module| module.name.clone())),
        });
        if task.archived_at.is_some() {
            value["archived"] = json!(true);
        }
        if !task.agent.is_empty() {
            value["agent"] = json!(task.agent);
        }
        if task.agent_session != AgentSession::None {
            value["agent_session"] = json!(task.agent_session.as_str());
        }
        if let Some(hash) = &task.commit_hash {
            value["commit"] = json!(hash);
        }
        if let Some(at) = task.commit_at {
            value["commit_at"] = json!(at);
        }
        if full {
            value["project"] = json!(self.project.name);
            value["notes"] = json!(task.notes);
            value["created_at"] = json!(task.created_at);
            value["completed_at"] = json!(task.completed_at);
        } else if !task.notes.is_empty() {
            value["has_notes"] = json!(true);
        }
        value
    }

    /// A lane by name ("In Progress") or status word ("doing", "to do", "done").
    fn lane(&self, wanted: &str) -> Result<&Lane, CoreError> {
        let wanted = wanted.trim().to_lowercase();
        if let Some(lane) = self.lanes.iter().find(|lane| lane.name.to_lowercase() == wanted) {
            return Ok(lane);
        }
        let status = match wanted.replace(['-', '_'], " ").as_str() {
            "backlog" => Some(TaskStatus::Backlog),
            "todo" | "to do" => Some(TaskStatus::Todo),
            "doing" | "in progress" | "started" => Some(TaskStatus::Doing),
            "done" | "complete" | "completed" | "closed" => Some(TaskStatus::Done),
            _ => None,
        };
        status.and_then(|status| self.lanes.iter().find(|lane| lane.status == status)).ok_or_else(|| {
            let names: Vec<&str> = self.lanes.iter().map(|lane| lane.name.as_str()).collect();
            CoreError::invalid(format!("No lane '{wanted}' in {}. Lanes: {}.", self.project.key, names.join(", ")))
        })
    }

    /// For filtering: the lane with this name, or every lane with this status ("doing" is In Progress
    /// and Review).
    fn lanes_matching(&self, wanted: &str) -> Result<Vec<String>, CoreError> {
        let lane = self.lane(wanted)?;
        if lane.name.eq_ignore_ascii_case(wanted.trim()) {
            return Ok(vec![lane.id.clone()]);
        }
        Ok(self.lanes.iter().filter(|other| other.status == lane.status).map(|other| other.id.clone()).collect())
    }

    fn label_ids(&self, names: &[String]) -> Result<Vec<String>, CoreError> {
        names
            .iter()
            .map(|name| {
                self.labels
                    .iter()
                    .find(|label| label.name.eq_ignore_ascii_case(name.trim()))
                    .map(|label| label.id.clone())
                    .ok_or_else(|| {
                        let known: Vec<&str> = self.labels.iter().map(|label| label.name.as_str()).collect();
                        CoreError::invalid(format!(
                            "No label '{name}' in {}. Labels: {}.",
                            self.project.key,
                            if known.is_empty() { "none yet".to_string() } else { known.join(", ") }
                        ))
                    })
            })
            .collect()
    }

    fn module_id(&self, name: &str) -> Result<Option<String>, CoreError> {
        if name.trim().is_empty() {
            return Ok(None);
        }
        self.modules
            .iter()
            .find(|module| module.name.eq_ignore_ascii_case(name.trim()))
            .map(|module| Some(module.id.clone()))
            .ok_or_else(|| {
                let known: Vec<&str> = self.modules.iter().map(|module| module.name.as_str()).collect();
                CoreError::invalid(format!(
                    "No module '{name}' in {}. Modules: {}.",
                    self.project.key,
                    if known.is_empty() { "none yet".to_string() } else { known.join(", ") }
                ))
            })
    }
}

fn project_by_key(store: &ProjectStore, key: &str) -> Result<Project, CoreError> {
    let projects = store.projects(true)?;
    projects
        .iter()
        .find(|project| project.key.eq_ignore_ascii_case(key.trim()))
        .or_else(|| projects.iter().find(|project| project.name.eq_ignore_ascii_case(key.trim())))
        .cloned()
        .ok_or_else(|| {
            let keys: Vec<String> =
                projects.iter().filter(|p| !p.archived).map(|p| format!("{} ({})", p.key, p.name)).collect();
            let known = if keys.is_empty() { "none yet; create one in the app".to_string() } else { keys.join(", ") };
            CoreError::invalid(format!("No project '{key}'. Projects: {known}."))
        })
}

/// `WEB-12` → the project's context and the task.
fn find_task(store: &ProjectStore, id: &str) -> Result<(Context, TaskItem), CoreError> {
    let id = id.trim();
    let (key, number) = id
        .rsplit_once('-')
        .and_then(|(key, number)| number.parse::<i64>().ok().map(|number| (key, number)))
        .ok_or_else(|| CoreError::invalid(format!("'{id}' is not a task id. Ids look like WEB-12.")))?;
    let context = Context::load(store, project_by_key(store, key)?)?;
    let task = store
        .tasks(context.project.id.clone())?
        .into_iter()
        .chain(store.archived_tasks(context.project.id.clone())?)
        .find(|task| task.number == number)
        .ok_or_else(|| CoreError::invalid(format!("No task {id}.")))?;
    Ok((context, task))
}

fn parse_priority(text: &str) -> Result<Priority, CoreError> {
    let text = text.trim().to_lowercase();
    let text = if text == "no priority" || text.is_empty() { "none".to_string() } else { text };
    Priority::parse(&text)
        .ok_or_else(|| CoreError::invalid(format!("Priority '{text}' is not one of none, low, medium, high, urgent.")))
}

fn parse_kind(text: &str) -> Result<TaskKind, CoreError> {
    let text = text.trim().to_lowercase();
    TaskKind::parse(&text)
        .ok_or_else(|| CoreError::invalid(format!("Type '{text}' is not one of task, bug, feature, improvement.")))
}

fn list_projects(store: &ProjectStore) -> Result<Value, CoreError> {
    let mut projects = Vec::new();
    for project in store.projects(false)? {
        let context = Context::load(store, project)?;
        let tasks = store.tasks(context.project.id.clone())?;
        let open = tasks.iter().filter(|task| task.status != TaskStatus::Done).count();
        projects.push(json!({
            "key": context.project.key,
            "name": context.project.name,
            "open_tasks": open,
            "done_tasks": tasks.len() - open,
            "lanes": context.lanes.iter().map(|lane| json!({ "name": lane.name, "status": lane.status.as_str() })).collect::<Vec<_>>(),
            "labels": context.labels.iter().map(|label| label.name.clone()).collect::<Vec<_>>(),
            "modules": context.modules.iter().map(|module| module.name.clone()).collect::<Vec<_>>(),
        }));
    }
    Ok(json!(projects))
}

fn list_tasks(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let context = Context::load(store, project_by_key(store, &args.required("project")?)?)?;
    let lanes = args.text("status").filter(|s| !s.is_empty()).map(|s| context.lanes_matching(&s)).transpose()?;
    // The command sends `labels` (from --label); MCP sends `label`.
    let label_names = args.text("label").filter(|s| !s.is_empty()).map(|s| vec![s]).or_else(|| args.list("labels"));
    let label = label_names.filter(|names| !names.is_empty()).map(|names| context.label_ids(&names)).transpose()?;
    let module = args.text("module").filter(|s| !s.is_empty()).map(|s| context.module_id(&s)).transpose()?.flatten();
    let agent = args.name("agent")?.map(|s| normalize_agent(&s)).transpose()?;
    let session = args
        .text("session")
        .or_else(|| args.text("agent_session"))
        .filter(|s| !s.is_empty())
        .map(|s| parse_session(&s))
        .transpose()?;
    let held = |task: &&TaskItem| {
        agent.as_ref().is_none_or(|agent| &task.agent == agent)
            && session.is_none_or(|session| task.agent_session == session)
    };
    let parent = args
        .text("parent")
        .filter(|s| !s.trim().is_empty())
        .map(|id| find_task(store, &id).map(|(_, t)| t.id))
        .transpose()?;
    let include_done = args.flag("include_done")
        || lanes.as_ref().is_some_and(|ids| {
            context.lanes.iter().any(|lane| ids.contains(&lane.id) && lane.status == TaskStatus::Done)
        });
    if args.flag("archived") {
        let archived = store.archived_tasks(context.project.id.clone())?;
        return Ok(json!(archived.iter().filter(held).map(|task| context.task_json(task, false)).collect::<Vec<_>>()));
    }
    // Board order: lane by lane, then each lane's order.
    let mut tasks = store.tasks(context.project.id.clone())?;
    let blocked_ids: HashSet<String> = store.blocked_task_ids(Some(context.project.id.clone()))?.into_iter().collect();
    let only_blocked = args.flag("blocked");
    tasks.sort_by_key(|task| {
        (context.lanes.iter().position(|lane| lane.id == task.lane_id).unwrap_or(usize::MAX), task.sort_order)
    });
    let listed: Vec<Value> = tasks
        .iter()
        .filter(|task| include_done || task.status != TaskStatus::Done)
        .filter(|task| !only_blocked || blocked_ids.contains(&task.id))
        .filter(|task| lanes.as_ref().is_none_or(|ids| ids.contains(&task.lane_id)))
        .filter(|task| label.as_ref().is_none_or(|ids| ids.iter().all(|id| task.label_ids.contains(id))))
        .filter(|task| module.as_ref().is_none_or(|id| task.module_id.as_ref() == Some(id)))
        .filter(held)
        .filter(|task| parent.as_ref().is_none_or(|id| task.parent_id.as_ref() == Some(id)))
        .map(|task| {
            let mut item = context.task_json(task, false);
            if blocked_ids.contains(&task.id) {
                item["blocked"] = json!(true);
            }
            if let Some(pid) = &task.parent_id
                && let Some(p) = tasks.iter().find(|t| &t.id == pid)
            {
                item["parent"] = json!(format!("{}-{}", context.project.key, p.number));
            }
            item
        })
        .collect();
    Ok(json!(listed))
}

fn get_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let mut value = context.task_json(&task, true);
    let blocked_ids: HashSet<String> = store.blocked_task_ids(Some(context.project.id.clone()))?.into_iter().collect();
    if blocked_ids.contains(&task.id) {
        value["blocked"] = json!(true);
    }
    let links = store.item_links(Some(task.id.clone()))?;
    value["links"] =
        json!(links.iter().map(|link| format_link_json(store, &task.id, link)).collect::<Result<Vec<_>, _>>()?);
    if let Some(pid) = &task.parent_id {
        let all = store
            .tasks(context.project.id.clone())?
            .into_iter()
            .chain(store.archived_tasks(context.project.id.clone())?);
        if let Some(p) = all.into_iter().find(|t| &t.id == pid) {
            value["parent"] = json!(format!("{}-{}", context.project.key, p.number));
        }
    }
    value["subtasks"] =
        json!(store.subtasks(task.id.clone())?.iter().map(|child| context.task_json(child, false)).collect::<Vec<_>>());
    value["history"] = json!(
        store
            .task_history(task.id.clone())?
            .into_iter()
            .map(|change| json!({
                "at": change.at,
                "field": change.field,
                "from": change.old_value,
                "to": change.new_value,
                "actor": change.actor,
            }))
            .collect::<Vec<_>>()
    );
    Ok(value)
}

fn search_tasks(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let limit = args.0.get("limit").and_then(Value::as_u64).unwrap_or(20).min(100) as u32;
    let found = store.search(args.required("query")?, limit)?;
    let projects = store.projects(false)?;
    let mut results = Vec::new();
    for task in found.tasks {
        if let Some(project) = projects.iter().find(|project| project.id == task.project_id) {
            results.push(Context::load(store, project.clone())?.task_json(&task, false));
        }
    }
    Ok(json!(results))
}

fn create_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let context = Context::load(store, project_by_key(store, &args.required("project")?)?)?;
    let lane = match args.text("status").filter(|s| !s.is_empty()) {
        Some(status) => context.lane(&status)?.clone(),
        None => context.lane("todo").or_else(|_| context.lane("backlog"))?.clone(),
    };
    // Check everything before creating, so a bad label leaves no half-made task behind.
    let labels = args.list("labels").map(|names| context.label_ids(&names)).transpose()?;
    let module = args.text("module").map(|name| context.module_id(&name)).transpose()?.flatten();
    let parent = args
        .text("parent")
        .filter(|p| !p.trim().is_empty())
        .map(|id| {
            let (_, p) = find_task(store, &id)?;
            if p.project_id != context.project.id {
                return Err(CoreError::invalid("A parent work item must be in the same project."));
            }
            Ok(p.id)
        })
        .transpose()?;
    let priority = args.text("priority").map(|p| parse_priority(&p)).transpose()?;
    let kind = args.text("type").map(|k| parse_kind(&k)).transpose()?;
    let due = args.text("due").filter(|d| !d.trim().is_empty());
    if let Some(due) = &due {
        crate::model::validate_date(due)?;
    }

    let created = store.create_task(lane.id.clone(), args.required("title")?, args.flag("top"))?;
    let task = TaskItem {
        notes: args.text("notes").unwrap_or_default(),
        priority: priority.unwrap_or(created.priority),
        kind: kind.unwrap_or(created.kind),
        due_date: due,
        module_id: module,
        parent_id: parent,
        ..created.clone()
    };
    let mut task = if task != created { store.update_task(task)? } else { task };
    if let Some(labels) = labels.filter(|labels| !labels.is_empty()) {
        task = store.set_task_labels(task.id.clone(), labels)?;
    }
    Ok(context.task_json(&task, true))
}

fn update_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, saved) = find_task(store, &args.required("id")?)?;
    let mut task = saved.clone();
    if let Some(title) = args.text("title") {
        task.title = title;
    }
    if let Some(notes) = args.text("notes") {
        task.notes = notes;
    }
    if let Some(more) = args.text("append_notes").filter(|text| !text.trim().is_empty()) {
        task.notes = if task.notes.trim().is_empty() { more } else { format!("{}\n\n{}", task.notes.trim_end(), more) };
    }
    if let Some(priority) = args.text("priority") {
        task.priority = parse_priority(&priority)?;
    }
    if let Some(kind) = args.text("type") {
        task.kind = parse_kind(&kind)?;
    }
    if let Some(due) = args.text("due") {
        task.due_date = if due.trim().is_empty() { None } else { Some(due.trim().to_string()) };
    }
    if let Some(module) = args.text("module") {
        task.module_id = context.module_id(&module)?;
    }
    if let Some(parent) = args.text("parent") {
        task.parent_id = if parent.trim().is_empty() {
            None
        } else {
            let (_, p) = find_task(store, &parent)?;
            Some(p.id)
        };
    }
    let mut labels = task.label_ids.clone();
    if let Some(names) = args.list("labels") {
        labels = context.label_ids(&names)?;
    }
    for id in args.list("add_labels").map(|names| context.label_ids(&names)).transpose()?.unwrap_or_default() {
        if !labels.contains(&id) {
            labels.push(id);
        }
    }
    let removed = args.list("remove_labels").map(|names| context.label_ids(&names)).transpose()?.unwrap_or_default();
    labels.retain(|id| !removed.contains(id));
    let lane =
        args.text("status").filter(|s| !s.is_empty()).map(|status| context.lane(&status).cloned()).transpose()?;
    let session = args.text("agent_session").filter(|s| !s.is_empty()).map(|s| parse_session(&s)).transpose()?;
    if let Some(session) = session {
        if !session.holds() {
            return Err(CoreError::invalid(
                "agent_session takes working or blocked. Use release_task to hand an item back.",
            ));
        }
        if !saved.agent_session.holds() {
            return Err(CoreError::invalid("No agent holds this item. Claim it first with claim_task."));
        }
    }
    let agent = args.name("agent")?;
    let claim = args.name("claim")?;
    if session.is_some() && (agent.is_none() || claim.is_none()) {
        return Err(CoreError::invalid(
            "agent_session needs agent and claim: your agent name and the claim key claim_task gave you.",
        ));
    }

    if task != saved {
        task = store.update_task(task)?;
    }
    let mut sorted_old = saved.label_ids.clone();
    sorted_old.sort();
    let mut sorted_new = labels.clone();
    sorted_new.sort();
    if sorted_old != sorted_new {
        task = store.set_task_labels(task.id.clone(), labels)?;
    }
    if let Some(session) = session {
        task = store.set_agent_session(task.id.clone(), session, agent, claim)?;
    }
    if let Some(lane) = lane.filter(|lane| lane.id != task.lane_id) {
        task = store.move_task(task.id.clone(), lane.id, 0)?;
    }
    if let Some(commit) = args.text("commit") {
        task = store.link_task_commit(task.id.clone(), commit)?;
    }
    Ok(context.task_json(&task, true))
}

fn claim_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let agent = args.name("agent")?.ok_or_else(|| CoreError::invalid("'agent' is required."))?;
    let claimed = store.claim_task(task.id, agent, args.name("claim")?, args.flag("force"))?;
    // The key goes only to the session that claimed: lists and get_task never show it.
    let mut value = context.task_json(&claimed, true);
    value["claim"] = json!(claimed.agent_claim);
    Ok(value)
}

fn release_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let released = store.release_task(task.id, args.name("agent")?, args.name("claim")?)?;
    Ok(context.task_json(&released, true))
}

fn parse_session(text: &str) -> Result<AgentSession, CoreError> {
    match AgentSession::parse(&text.trim().to_lowercase()) {
        Some(session) if session != AgentSession::None => Ok(session),
        _ => Err(CoreError::invalid(format!("'{text}' is not an agent session. Use working, blocked, or idle."))),
    }
}

fn next_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let single_project = projects_single(args);
    let projects = match args.text("project").filter(|text| !text.trim().is_empty()) {
        Some(wanted) => vec![project_by_key(store, &wanted)?],
        None => store.projects(false)?,
    };
    let label_filter = args.text("label").filter(|text| !text.trim().is_empty());
    let module_filter = args.text("module").filter(|text| !text.trim().is_empty());

    let priority_rank = |priority: Priority| match priority {
        Priority::Urgent => 0_u8,
        Priority::High => 1,
        Priority::Medium => 2,
        Priority::Low => 3,
        _ => 4,
    };

    type RankKey = (u8, u8, String, i64, i64);
    let mut best: Option<(RankKey, Value)> = None;
    for project in projects {
        let context = Context::load(store, project)?;
        let label_id = match (&label_filter, single_project) {
            (Some(name), true) => context.label_ids(std::slice::from_ref(name))?.into_iter().next(),
            (Some(name), false) => {
                context.labels.iter().find(|l| l.name.eq_ignore_ascii_case(name.trim())).map(|l| l.id.clone())
            }
            (None, _) => None,
        };
        if label_filter.is_some() && label_id.is_none() {
            continue;
        }
        let module_id = match (&module_filter, single_project) {
            (Some(name), true) => context.module_id(name)?,
            (Some(name), false) => {
                context.modules.iter().find(|m| m.name.eq_ignore_ascii_case(name.trim())).map(|m| m.id.clone())
            }
            (None, _) => None,
        };
        if module_filter.is_some() && module_id.is_none() {
            continue;
        }
        let todo_lane_ids: Vec<&str> =
            context.lanes.iter().filter(|lane| lane.status == TaskStatus::Todo).map(|lane| lane.id.as_str()).collect();
        for task in store.tasks(context.project.id.clone())? {
            if task.archived_at.is_some() || !todo_lane_ids.contains(&task.lane_id.as_str()) {
                continue;
            }
            if let Some(ref id) = label_id
                && !task.label_ids.contains(id)
            {
                continue;
            }
            if let Some(ref id) = module_id
                && task.module_id.as_ref() != Some(id)
            {
                continue;
            }
            let due_missing = u8::from(task.due_date.is_none());
            let due_key = task.due_date.clone().unwrap_or_default();
            let key = (priority_rank(task.priority), due_missing, due_key, task.sort_order, task.created_at);
            if best.as_ref().is_none_or(|(best_key, _)| key < *best_key) {
                best = Some((key, context.task_json(&task, true)));
            }
        }
    }
    Ok(best.map(|(_, value)| value).unwrap_or(Value::Null))
}

fn projects_single(args: &Args) -> bool {
    args.text("project").is_some_and(|text| !text.trim().is_empty())
}

fn create_tasks(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let project_key = args.required("project")?;
    let items = args
        .0
        .get("tasks")
        .and_then(Value::as_array)
        .filter(|list| !list.is_empty())
        .ok_or_else(|| CoreError::invalid("'tasks' must be a non-empty array."))?;
    let mut created = Vec::with_capacity(items.len());
    for item in items {
        let mut map =
            item.as_object().cloned().ok_or_else(|| CoreError::invalid("Each entry in 'tasks' must be an object."))?;
        map.entry("project".to_string()).or_insert_with(|| json!(project_key));
        created.push(create_task(store, &Args(map))?);
    }
    Ok(json!(created))
}

fn create_label(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let project = project_by_key(store, &args.required("project")?)?;
    let name = args.required("name")?;
    let color = args.text("color").filter(|c| !c.trim().is_empty()).unwrap_or_else(|| "blue".to_string());
    let label = store.create_label(project.id, name, color)?;
    Ok(json!({ "id": label.id, "project": project.key, "name": label.name, "color": label.color }))
}

fn create_module(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let project = project_by_key(store, &args.required("project")?)?;
    let name = args.required("name")?;
    let description = args.text("description").unwrap_or_default();
    let module = store.create_module(project.id, name, description)?;
    Ok(json!({ "id": module.id, "project": project.key, "name": module.name, "description": module.description }))
}

fn archive_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    Ok(context.task_json(&store.archive_task(task.id)?, true))
}

fn restore_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    Ok(context.task_json(&store.restore_task(task.id)?, true))
}

fn format_link_json(store: &ProjectStore, perspective_task_id: &str, link: &ItemLink) -> Result<Value, CoreError> {
    let outgoing = link.source_item == perspective_task_id;
    let target = match link.kind {
        LinkKind::Blocks | LinkKind::Relates => {
            let other_id = if outgoing { link.target_item.as_deref().unwrap_or("") } else { &link.source_item };
            task_key_by_id(store, other_id)?
        }
        LinkKind::Evidence => link.target_ref.clone().unwrap_or_default(),
    };
    let relation = match (link.kind, outgoing) {
        (LinkKind::Blocks, true) => "blocks",
        (LinkKind::Blocks, false) => "blocked_by",
        (LinkKind::Relates, _) => "relates",
        (LinkKind::Evidence, _) => "evidence",
    };
    Ok(json!({
        "id": link.id,
        "kind": link.kind.as_str(),
        "relation": relation,
        "target": target,
        "created_at": link.created_at,
    }))
}

fn task_key_by_id(store: &ProjectStore, task_id: &str) -> Result<String, CoreError> {
    for project in store.projects(true)? {
        for task in store.tasks(project.id.clone())?.into_iter().chain(store.archived_tasks(project.id)?) {
            if task.id == task_id {
                return Ok(format!("{}-{}", project.key, task.number));
            }
        }
    }
    Ok(task_id.to_string())
}

fn link_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (_, source) = find_task(store, &args.required("id")?)?;
    let kind_str = args.required("kind")?.trim().to_lowercase();
    let kind = LinkKind::parse(&kind_str).ok_or_else(|| {
        CoreError::invalid(format!("Link kind '{kind_str}' is not one of blocks, relates, evidence."))
    })?;
    let target_arg = args.required("target")?;
    let link = match kind {
        LinkKind::Blocks | LinkKind::Relates => {
            let (_, target) = find_task(store, &target_arg)?;
            store.create_item_link(source.id.clone(), kind, Some(target.id), None)?
        }
        LinkKind::Evidence => store.create_item_link(source.id.clone(), kind, None, Some(target_arg))?,
    };
    format_link_json(store, &source.id, &link)
}

fn unlink_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (_, task) = find_task(store, &args.required("id")?)?;
    let link_id = args.required("link_id")?;
    let links = store.item_links(Some(task.id.clone()))?;
    if !links.iter().any(|l| l.id == link_id) {
        return Err(CoreError::not_found(&link_id));
    }
    store.delete_item_link(link_id.clone())?;
    Ok(json!({ "unlinked": link_id }))
}

fn parse_duration_seconds(raw: &str) -> Result<i64, CoreError> {
    let text = raw.trim().to_lowercase();
    if text.is_empty() {
        return Err(CoreError::invalid("Duration is required (e.g. 30m, 1h30m, 90s)."));
    }
    if let Ok(minutes) = text.parse::<i64>() {
        return Ok(minutes * 60);
    }
    let mut total = 0_i64;
    let mut num = String::new();
    for ch in text.chars() {
        if ch.is_ascii_digit() {
            num.push(ch);
        } else if matches!(ch, 'h' | 'm' | 's') {
            let value: i64 = num.parse().map_err(|_| CoreError::invalid(format!("Invalid duration '{raw}'.")))?;
            num.clear();
            total += match ch {
                'h' => value * 3600,
                'm' => value * 60,
                _ => value,
            };
        } else if !ch.is_whitespace() {
            return Err(CoreError::invalid(format!("Invalid duration '{raw}'. Use formats like 30m, 1h30m, 45s.")));
        }
    }
    if !num.is_empty() {
        let value: i64 = num.parse().map_err(|_| CoreError::invalid(format!("Invalid duration '{raw}'.")))?;
        total += value * 60;
    }
    if total <= 0 {
        return Err(CoreError::invalid("Duration must be greater than zero."));
    }
    Ok(total)
}

fn log_time(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let seconds = parse_duration_seconds(&args.required("duration")?)?;
    let note = args.text("note").unwrap_or_default();
    let entry = store.log_time(task.id, seconds, note)?;
    Ok(json!({ "task": format!("{}-{}", context.project.key, task.number), "entry": entry }))
}

fn list_time(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let entries = store.time_entries(task.id)?;
    let total_seconds: i64 = entries.iter().map(|e| e.seconds).sum();
    Ok(
        json!({ "task": format!("{}-{}", context.project.key, task.number), "total_seconds": total_seconds, "entries": entries }),
    )
}

fn start_timer(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let note = args.text("note").unwrap_or_default();
    let entry = store.start_timer(task.id, note)?;
    Ok(json!({ "task": format!("{}-{}", context.project.key, task.number), "entry": entry }))
}

fn stop_timer(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let entry = store.stop_timer(task.id)?;
    Ok(json!({ "task": format!("{}-{}", context.project.key, task.number), "entry": entry }))
}

fn delete_task(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let (context, task) = find_task(store, &args.required("id")?)?;
    let id = format!("{}-{}", context.project.key, task.number);
    store.delete_task(task.id)?;
    Ok(json!({ "deleted": id }))
}

// MARK: MCP

/// Answers one MCP (JSON-RPC 2.0) message. Notifications get no answer.
pub fn handle_mcp(store: &Arc<ProjectStore>, message: &Value) -> Option<Value> {
    let id = message.get("id").cloned();
    let method = message.get("method").and_then(Value::as_str).unwrap_or("");
    let params = message.get("params").cloned().unwrap_or(Value::Null);
    let result = match method {
        "initialize" => {
            let client = params
                .get("clientInfo")
                .and_then(|info| info.get("name"))
                .and_then(Value::as_str)
                .map(str::trim)
                .filter(|name| !name.is_empty())
                .unwrap_or("mcp");
            store.set_actor(client);
            Ok(json!({
                "protocolVersion": params.get("protocolVersion").and_then(Value::as_str).unwrap_or("2025-06-18"),
                "capabilities": { "tools": {} },
                "serverInfo": { "name": "openboard", "version": env!("CARGO_PKG_VERSION") },
                "instructions": guide(),
            }))
        }
        "ping" => Ok(json!({})),
        "tools/list" => Ok(json!({
            "tools": TOOLS.iter().map(|tool| json!({
                "name": tool.name,
                "description": tool.description,
                "inputSchema": (tool.schema)(),
            })).collect::<Vec<_>>()
        })),
        "tools/call" => {
            let name = params.get("name").and_then(Value::as_str).unwrap_or("");
            let args = params.get("arguments").cloned().unwrap_or_else(|| json!({}));
            // Tool errors are answers the agent can read and fix, not protocol errors.
            let (text, is_error) = if let Some(tool) = TOOLS.iter().find(|tool| tool.name == name) {
                match missing_argument(tool, &args).map_or_else(|| call(store, name, &args), Err) {
                    Ok(value) => (serde_json::to_string_pretty(&value).unwrap_or_default(), false),
                    Err(error) => (error.to_string(), true),
                }
            } else {
                (format!("Unknown tool '{name}'."), true)
            };
            Ok(json!({ "content": [{ "type": "text", "text": text }], "isError": is_error }))
        }
        _ if id.is_none() => return None,
        _ => Err(json!({ "code": -32601, "message": format!("Method not found: {method}") })),
    };
    let id = id?;
    Some(match result {
        Ok(result) => json!({ "jsonrpc": "2.0", "id": id, "result": result }),
        Err(error) => json!({ "jsonrpc": "2.0", "id": id, "error": error }),
    })
}

/// The first argument the tool's schema requires that the call leaves out, as an error. The command
/// line skips this check: there a person may release a claim without naming its agent.
fn missing_argument(tool: &Tool, args: &Value) -> Option<CoreError> {
    let schema = (tool.schema)();
    let required = schema.get("required").and_then(Value::as_array)?;
    required.iter().filter_map(Value::as_str).find_map(|key| {
        let given = args.get(key).is_some_and(|value| !value.is_null() && value.as_str() != Some(""));
        (!given).then(|| CoreError::invalid(format!("'{key}' is required.")))
    })
}

// MARK: Command line

/// What a command line asks for.
#[derive(Debug, PartialEq)]
pub enum Command {
    Help,
    Mcp,
    Tool(&'static str, Value),
    /// Delete needs `--yes`; without it the command explains instead.
    Refused(String),
}

/// An argument that is an option name (`--force`), not a value. Values like `--- notes` or `-1` pass.
fn looks_like_option(value: &str) -> bool {
    value.strip_prefix("--").is_some_and(|name| {
        name.starts_with(|c: char| c.is_ascii_lowercase()) && name.chars().all(|c| c.is_ascii_lowercase() || c == '-')
    })
}

/// Turns `openboard edit WEB-12 --title X --add-label Bug` into a tool and its arguments. `--store`
/// is taken out before this.
pub fn parse_command(args: &[String]) -> Result<Command, CoreError> {
    let Some((command, rest)) = args.split_first() else { return Ok(Command::Help) };
    let mut positional = Vec::new();
    let mut options = Map::new();
    let mut index = 0;
    while index < rest.len() {
        let arg = &rest[index];
        if let Some(name) = arg.strip_prefix("--") {
            let key = name.replace('-', "_");
            match key.as_str() {
                "all" | "top" | "yes" | "archived" | "force" | "blocked" => {
                    options.insert(key, json!(true));
                }
                "no_due" => {
                    options.insert("due".into(), json!(""));
                }
                "no_module" => {
                    options.insert("module".into(), json!(""));
                }
                "no_parent" => {
                    options.insert("parent".into(), json!(""));
                }
                "no_commit" => {
                    options.insert("commit".into(), json!(""));
                }
                _ => {
                    let value = rest
                        .get(index + 1)
                        .filter(|value| !looks_like_option(value))
                        .ok_or_else(|| CoreError::invalid(format!("--{name} needs a value.")))?;
                    index += 1;
                    let key = match key.as_str() {
                        "label" => "labels".to_string(),
                        "add_label" => "add_labels".to_string(),
                        "remove_label" => "remove_labels".to_string(),
                        _ => key,
                    };
                    if key.ends_with("labels") {
                        let list = options.entry(key).or_insert_with(|| json!([]));
                        if let Some(items) = list.as_array_mut() {
                            items.extend(value.split(',').map(|part| json!(part.trim())));
                        }
                    } else if key == "limit" {
                        options.insert(
                            key,
                            json!(value.parse::<u64>().map_err(|_| CoreError::invalid("--limit takes a number."))?),
                        );
                    } else {
                        options.insert(key, json!(value));
                    }
                }
            }
        } else {
            positional.push(arg.clone());
        }
        index += 1;
    }
    let need = |count: usize, usage: &str| -> Result<(), CoreError> {
        if positional.len() < count { Err(CoreError::invalid(format!("Usage: openboard {usage}"))) } else { Ok(()) }
    };
    // Commands on one item take exactly its id, so a stray word (`--force false`) is refused instead
    // of dropped.
    let exactly = |count: usize, usage: &str| -> Result<(), CoreError> {
        need(count, usage)?;
        match positional.get(count) {
            Some(extra) => Err(CoreError::invalid(format!("Unexpected '{extra}'. Usage: openboard {usage}"))),
            None => Ok(()),
        }
    };
    let tool = match command.as_str() {
        "help" | "--help" | "-h" => return Ok(Command::Help),
        "mcp" => return Ok(Command::Mcp),
        "projects" => "list_projects",
        "tasks" => {
            need(1, "tasks <PROJECT> [--status S] [--label L] [--module M] [--agent A] [--session S] [--all]")?;
            options.insert("project".into(), json!(positional[0]));
            if options.remove("all").is_some() {
                options.insert("include_done".into(), json!(true));
            }
            "list_tasks"
        }
        "next" => {
            if let Some(project) = positional.first() {
                options.insert("project".into(), json!(project));
            }
            if let Some(Value::Array(labels)) = options.remove("labels")
                && let Some(first) = labels.into_iter().next()
            {
                options.insert("label".into(), first);
            }
            "next_task"
        }
        "show" | "history" => {
            exactly(1, "show <ID>")?;
            options.insert("id".into(), json!(positional[0]));
            "get_task"
        }
        "search" => {
            need(1, "search <WORDS> [--limit N]")?;
            options.insert("query".into(), json!(positional.join(" ")));
            "search_tasks"
        }
        "add" => {
            need(
                2,
                "add <PROJECT> <TITLE> [--notes …] [--status …] [--priority …] [--type …] [--due …] [--label …] [--module …]",
            )?;
            options.insert("project".into(), json!(positional[0]));
            options.insert("title".into(), json!(positional[1..].join(" ")));
            "create_task"
        }
        "label-add" => {
            need(2, "label-add <PROJECT> <NAME> [--color blue]")?;
            options.insert("project".into(), json!(positional[0]));
            options.insert("name".into(), json!(positional[1..].join(" ")));
            "create_label"
        }
        "module-add" => {
            need(2, "module-add <PROJECT> <NAME> [--description …]")?;
            options.insert("project".into(), json!(positional[0]));
            options.insert("name".into(), json!(positional[1..].join(" ")));
            "create_module"
        }
        "edit" => {
            need(1, "edit <ID> [--title …] [--notes …] [--append-notes …] [--status …] [--priority …] [--label …] …")?;
            options.insert("id".into(), json!(positional[0]));
            "update_task"
        }
        "move" => {
            need(2, "move <ID> <LANE OR STATUS>")?;
            options.insert("id".into(), json!(positional[0]));
            options.insert("status".into(), json!(positional[1..].join(" ")));
            "update_task"
        }
        "done" => {
            exactly(1, "done <ID>")?;
            options.insert("id".into(), json!(positional[0]));
            options.insert("status".into(), json!("done"));
            "update_task"
        }
        "claim" => {
            exactly(1, "claim <ID> --agent <NAME> [--claim <KEY>] [--force]")?;
            options.insert("id".into(), json!(positional[0]));
            "claim_task"
        }
        "release" => {
            exactly(1, "release <ID> [--agent <NAME> --claim <KEY>]")?;
            options.insert("id".into(), json!(positional[0]));
            "release_task"
        }
        "time" => {
            need(1, "time <ID>")?;
            options.insert("id".into(), json!(positional[0]));
            "list_time"
        }
        "time-log" => {
            need(2, "time-log <ID> <DURATION> [--note …]")?;
            options.insert("id".into(), json!(positional[0]));
            options.insert("duration".into(), json!(positional[1]));
            "log_time"
        }
        "time-start" => {
            need(1, "time-start <ID> [--note …]")?;
            options.insert("id".into(), json!(positional[0]));
            "start_timer"
        }
        "time-stop" => {
            need(1, "time-stop <ID>")?;
            options.insert("id".into(), json!(positional[0]));
            "stop_timer"
        }
        "archive" | "restore" => {
            exactly(1, &format!("{command} <ID>"))?;
            options.insert("id".into(), json!(positional[0]));
            if command == "archive" { "archive_task" } else { "restore_task" }
        }
        "link" => {
            need(3, "link <ID> <blocks|relates|evidence> <TARGET>")?;
            options.insert("id".into(), json!(positional[0]));
            options.insert("kind".into(), json!(positional[1]));
            options.insert("target".into(), json!(positional[2..].join(" ")));
            "link_task"
        }
        "unlink" => {
            need(2, "unlink <ID> <LINK_ID>")?;
            options.insert("id".into(), json!(positional[0]));
            options.insert("link_id".into(), json!(positional[1]));
            "unlink_task"
        }
        "delete" => {
            exactly(1, "delete <ID> --yes")?;
            if options.remove("yes").is_none() {
                return Ok(Command::Refused(format!(
                    "Deleting {} can't be undone. Run `openboard delete {} --yes` to confirm.",
                    positional[0], positional[0]
                )));
            }
            options.insert("id".into(), json!(positional[0]));
            "delete_task"
        }
        other => return Err(CoreError::invalid(format!("Unknown command '{other}'. Run `openboard help`."))),
    };
    Ok(Command::Tool(tool, Value::Object(options)))
}

#[cfg(test)]
mod tests {
    #[test]
    fn the_built_in_guide_stops_before_the_notes_for_code_changes() {
        let guide = super::guide();
        assert!(guide.starts_with("# Working with OpenBoard tasks"));
        assert!(guide.contains("## Where the data is"));
        assert!(!guide.contains("Working on OpenBoard's code"));
        assert!(!guide.contains("<!--"));
    }

    use super::*;
    use crate::store::IN_MEMORY;

    fn store() -> Arc<ProjectStore> {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        let project = store.update_project(Project { key: "WEB".into(), ..project }).unwrap();
        store.create_label(project.id.clone(), "Bug".into(), "red".into()).unwrap();
        store.create_label(project.id.clone(), "Design".into(), "pink".into()).unwrap();
        store.create_module(project.id.clone(), "Launch".into(), String::new()).unwrap();
        store
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Result<Value, CoreError> {
        call(store, tool, &args)
    }

    #[test]
    fn agents_create_edit_and_move_tasks_by_names() {
        let store = store();
        let created = run(
            &store,
            "create_task",
            json!({
                "project": "web", "title": "Fix the header", "priority": "high", "type": "bug",
                "labels": ["bug"], "module": "launch", "due": "2026-12-01", "notes": "Repro on Safari."
            }),
        )
        .unwrap();
        assert_eq!(created["id"], "WEB-1");
        assert_eq!((created["status"].as_str(), created["lane"].as_str()), (Some("todo"), Some("To Do")));
        assert_eq!((created["priority"].as_str(), created["type"].as_str()), (Some("high"), Some("bug")));
        assert_eq!(created["labels"], json!(["Bug"]));
        assert_eq!(created["module"], "Launch");

        let updated = run(
            &store,
            "update_task",
            json!({
                "id": "web-1", "title": "Fix the sticky header", "append_notes": "Also on Chrome.",
                "add_labels": ["Design"], "remove_labels": ["Bug"], "status": "In Progress", "due": ""
            }),
        )
        .unwrap();
        assert_eq!(updated["title"], "Fix the sticky header");
        assert_eq!(updated["notes"], "Repro on Safari.\n\nAlso on Chrome.");
        assert_eq!(updated["labels"], json!(["Design"]));
        assert_eq!(updated["status"], "doing");
        assert_eq!(updated["due"], Value::Null);

        let task = run(&store, "get_task", json!({ "id": "WEB-1" })).unwrap();
        let fields: Vec<&str> =
            task["history"].as_array().unwrap().iter().filter_map(|c| c["field"].as_str()).collect();
        for field in ["created", "title", "notes", "labels", "status", "due date", "priority", "type", "module"] {
            assert!(fields.contains(&field), "history has no {field}: {fields:?}");
        }

        let web = store.projects(false).unwrap().remove(0);
        store.create_lane(web.id.clone(), "Review".into(), TaskStatus::Doing).unwrap();
        run(
            &store,
            "create_task",
            json!({ "project": "WEB", "title": "In review", "status": "Review", "labels": "Bug" }),
        )
        .unwrap();
        let doing = run(&store, "list_tasks", json!({ "project": "WEB", "status": "doing" })).unwrap();
        assert_eq!(doing.as_array().unwrap().len(), 2, "doing covers In Progress and Review: {doing}");
        assert_eq!(
            run(&store, "list_tasks", json!({ "project": "WEB", "status": "review" }))
                .unwrap()
                .as_array()
                .unwrap()
                .len(),
            1
        );
        assert_eq!(
            run(&store, "list_tasks", json!({ "project": "WEB", "labels": ["Bug"] })).unwrap()[0]["id"],
            "WEB-2"
        );
        assert!(run(&store, "list_tasks", json!({ "project": "WEB", "label": "Nope" })).is_err());
        run(&store, "delete_task", json!({ "id": "WEB-2" })).unwrap();

        run(&store, "update_task", json!({ "id": "WEB-1", "status": "done" })).unwrap();
        assert_eq!(run(&store, "list_tasks", json!({ "project": "WEB" })).unwrap(), json!([]));
        assert_eq!(
            run(&store, "list_tasks", json!({ "project": "WEB", "include_done": true }))
                .unwrap()
                .as_array()
                .unwrap()
                .len(),
            1
        );
        assert_eq!(
            run(&store, "list_tasks", json!({ "project": "WEB", "status": "done" })).unwrap().as_array().unwrap().len(),
            1
        );
        assert_eq!(run(&store, "search_tasks", json!({ "query": "sticky" })).unwrap()[0]["id"], "WEB-1");
        assert_eq!(run(&store, "list_projects", json!({})).unwrap()[0]["done_tasks"], 1);
    }

    #[test]
    fn bad_names_explain_what_exists_and_change_nothing() {
        let store = store();
        let error =
            run(&store, "create_task", json!({ "project": "WEB", "title": "X", "labels": ["Nope"] })).unwrap_err();
        assert!(error.to_string().contains("Labels: Bug, Design"), "{error}");
        assert!(
            run(&store, "list_tasks", json!({ "project": "WEB", "include_done": true }))
                .unwrap()
                .as_array()
                .unwrap()
                .is_empty()
        );

        assert!(
            run(&store, "create_task", json!({ "project": "NOPE", "title": "X" }))
                .unwrap_err()
                .to_string()
                .contains("WEB (Website)")
        );
        assert!(run(&store, "get_task", json!({ "id": "WEB" })).unwrap_err().to_string().contains("look like WEB-12"));
        assert!(run(&store, "update_task", json!({ "id": "WEB-9" })).is_err());
        assert!(
            run(&store, "create_task", json!({ "project": "WEB", "title": "X", "status": "later" }))
                .unwrap_err()
                .to_string()
                .contains("Lanes:")
        );
        assert!(run(&store, "create_task", json!({ "project": "WEB", "title": "X", "priority": "huge" })).is_err());
        assert!(run(&store, "create_task", json!({ "project": "WEB", "title": "X", "due": "2026-13-01" })).is_err());
        assert!(run(&store, "create_task", json!({ "project": "WEB", "title": "  " })).is_err());
        assert!(
            run(&store, "list_tasks", json!({ "project": "WEB", "include_done": true }))
                .unwrap()
                .as_array()
                .unwrap()
                .is_empty()
        );

        run(&store, "create_task", json!({ "project": "WEB", "title": "Keep" })).unwrap();
        // Archive hides it, get_task still finds it, restore brings it back.
        assert_eq!(run(&store, "archive_task", json!({ "id": "WEB-1" })).unwrap()["archived"], true);
        assert!(run(&store, "list_tasks", json!({ "project": "WEB" })).unwrap().as_array().unwrap().is_empty());
        assert_eq!(run(&store, "list_tasks", json!({ "project": "WEB", "archived": true })).unwrap()[0]["id"], "WEB-1");
        assert_eq!(run(&store, "get_task", json!({ "id": "WEB-1" })).unwrap()["archived"], true);
        assert!(run(&store, "restore_task", json!({ "id": "WEB-1" })).unwrap().get("archived").is_none());
        assert_eq!(run(&store, "list_tasks", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 1);
        assert_eq!(run(&store, "delete_task", json!({ "id": "WEB-1" })).unwrap()["deleted"], "WEB-1");
        assert!(!TOOLS.iter().any(|tool| tool.name == "delete_task"));
    }

    fn argv(line: &str) -> Vec<String> {
        line.split('|').map(str::to_string).collect()
    }

    #[test]
    fn agents_claim_filter_block_and_release_by_names() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Fix header" })).unwrap();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Write copy" })).unwrap();

        let claimed = run(&store, "claim_task", json!({ "id": "WEB-1", "agent": "claude" })).unwrap();
        let key = claimed["claim"].as_str().unwrap().to_string();
        assert_eq!((claimed["status"].as_str(), claimed["lane"].as_str()), (Some("doing"), Some("In Progress")));
        // Only the claiming session gets the key.
        assert!(run(&store, "get_task", json!({ "id": "WEB-1" })).unwrap().get("claim").is_none());
        assert_eq!((claimed["agent"].as_str(), claimed["agent_session"].as_str()), (Some("claude"), Some("working")));

        let error = run(&store, "claim_task", json!({ "id": "WEB-1", "agent": "codex" })).unwrap_err().to_string();
        assert!(error.contains("held by claude (working)"), "{error}");

        let mine =
            run(&store, "list_tasks", json!({ "project": "WEB", "agent": "claude", "session": "working" })).unwrap();
        assert_eq!(mine.as_array().unwrap().len(), 1);
        assert_eq!(mine[0]["id"], "WEB-1");
        assert!(run(&store, "list_tasks", json!({ "project": "WEB", "session": "busy" })).is_err());

        // The filter also answers to the field's own name.
        let held = run(&store, "list_tasks", json!({ "project": "WEB", "agent_session": "blocked" })).unwrap();
        assert_eq!(held.as_array().unwrap().len(), 0);

        let blocked = run(
            &store,
            "update_task",
            json!({ "id": "WEB-1", "agent_session": "blocked", "agent": "claude", "claim": key }),
        )
        .unwrap();
        assert_eq!(blocked["agent_session"], "blocked");
        let error =
            run(&store, "update_task", json!({ "id": "WEB-1", "agent_session": "working" })).unwrap_err().to_string();
        assert!(error.contains("needs agent"), "{error}");
        let error = run(
            &store,
            "update_task",
            json!({ "id": "WEB-1", "agent_session": "working", "agent": "codex", "claim": key }),
        )
        .unwrap_err()
        .to_string();
        assert!(error.contains("held by claude, not codex"), "{error}");
        assert!(
            run(
                &store,
                "update_task",
                json!({ "id": "WEB-2", "agent_session": "blocked", "agent": "claude", "claim": key })
            )
            .is_err()
        );
        assert!(
            run(&store, "update_task", json!({ "id": "WEB-1", "agent_session": "idle", "agent": "claude" })).is_err()
        );
        // Names come as strings only, and a blank one is refused rather than read as "anyone".
        assert!(run(&store, "claim_task", json!({ "id": "WEB-2", "agent": true })).is_err());
        assert!(run(&store, "release_task", json!({ "id": "WEB-1", "agent": "" })).is_err());

        let error = run(&store, "release_task", json!({ "id": "WEB-1", "agent": "codex" })).unwrap_err().to_string();
        assert!(error.contains("held by claude, not codex"), "{error}");
        let released = run(&store, "release_task", json!({ "id": "WEB-1", "agent": "claude", "claim": key })).unwrap();
        assert_eq!(released["agent_session"], "idle");
        let taken = run(&store, "claim_task", json!({ "id": "WEB-1", "agent": "codex" })).unwrap();
        assert_eq!(taken["agent"], "codex");

        let done = run(&store, "update_task", json!({ "id": "WEB-1", "status": "done" })).unwrap();
        assert_eq!(done["agent"], "codex");
        assert!(done.get("agent_session").is_none(), "{done}");

        // The archived list takes the same filters.
        run(&store, "claim_task", json!({ "id": "WEB-2", "agent": "claude" })).unwrap();
        run(&store, "archive_task", json!({ "id": "WEB-1" })).unwrap();
        run(&store, "archive_task", json!({ "id": "WEB-2" })).unwrap();
        let archived =
            run(&store, "list_tasks", json!({ "project": "WEB", "archived": true, "agent": "codex" })).unwrap();
        assert_eq!(archived.as_array().unwrap().iter().map(|t| t["id"].clone()).collect::<Vec<_>>(), ["WEB-1"]);
    }

    #[test]
    fn mcp_requires_the_agent_to_release() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Fix header" })).unwrap();
        let claimed = run(&store, "claim_task", json!({ "id": "WEB-1", "agent": "claude" })).unwrap();
        let call = |args: Value| {
            let message = json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/call",
                "params": { "name": "release_task", "arguments": args } });
            handle_mcp(&store, &message).unwrap()["result"].clone()
        };
        let refused = call(json!({ "id": "WEB-1" }));
        assert_eq!(refused["isError"], true);
        assert!(refused["content"][0]["text"].as_str().unwrap().contains("'agent' is required"), "{refused}");
        let refused = call(json!({ "id": "WEB-1", "agent": "claude" }));
        assert!(refused["content"][0]["text"].as_str().unwrap().contains("'claim' is required"), "{refused}");
        assert_eq!(call(json!({ "id": "WEB-1", "agent": "claude", "claim": claimed["claim"] }))["isError"], false);
    }

    #[test]
    fn claim_and_release_command_lines() {
        assert_eq!(
            parse_command(&argv("claim|WEB-3|--agent|claude|--force")).unwrap(),
            Command::Tool("claim_task", json!({ "id": "WEB-3", "agent": "claude", "force": true }))
        );
        assert_eq!(
            parse_command(&argv("release|WEB-3")).unwrap(),
            Command::Tool("release_task", json!({ "id": "WEB-3" }))
        );
        assert_eq!(
            parse_command(&argv("tasks|WEB|--agent|codex|--session|blocked")).unwrap(),
            Command::Tool("list_tasks", json!({ "project": "WEB", "agent": "codex", "session": "blocked" }))
        );
        assert_eq!(
            parse_command(&argv("edit|WEB-3|--agent-session|blocked|--agent|claude")).unwrap(),
            Command::Tool("update_task", json!({ "id": "WEB-3", "agent_session": "blocked", "agent": "claude" }))
        );
        assert!(parse_command(&argv("claim")).is_err());
        // A stray word or a missing value is refused instead of read some other way.
        assert!(parse_command(&argv("claim|WEB-3|--agent|claude|--force|false")).is_err());
        assert!(parse_command(&argv("claim|WEB-3|--agent|--force")).is_err());
        assert!(parse_command(&argv("release|WEB-3|WEB-4")).is_err());
        // Values that only start with dashes still pass.
        assert_eq!(
            parse_command(&argv("edit|WEB-3|--notes|--- draft")).unwrap(),
            Command::Tool("update_task", json!({ "id": "WEB-3", "notes": "--- draft" }))
        );
    }

    #[test]
    fn command_lines_become_tool_calls() {
        assert_eq!(parse_command(&[]).unwrap(), Command::Help);
        assert_eq!(
            parse_command(&argv("add|WEB|Fix the header|--label|Bug,Design|--priority|high|--top")).unwrap(),
            Command::Tool(
                "create_task",
                json!({
                    "project": "WEB", "title": "Fix the header", "labels": ["Bug", "Design"], "priority": "high", "top": true
                })
            )
        );
        assert_eq!(
            parse_command(&argv("edit|WEB-1|--add-label|Bug|--add-label|Docs|--no-due|--append-notes|Done.")).unwrap(),
            Command::Tool(
                "update_task",
                json!({ "id": "WEB-1", "add_labels": ["Bug", "Docs"], "due": "", "append_notes": "Done." })
            )
        );
        assert_eq!(
            parse_command(&argv("move|WEB-1|In|Progress")).unwrap(),
            Command::Tool("update_task", json!({ "id": "WEB-1", "status": "In Progress" }))
        );
        assert_eq!(
            parse_command(&argv("tasks|WEB|--all")).unwrap(),
            Command::Tool("list_tasks", json!({ "project": "WEB", "include_done": true }))
        );
        assert!(matches!(parse_command(&argv("delete|WEB-1")).unwrap(), Command::Refused(_)));
        assert_eq!(
            parse_command(&argv("archive|WEB-1")).unwrap(),
            Command::Tool("archive_task", json!({ "id": "WEB-1" }))
        );
        assert_eq!(
            parse_command(&argv("restore|WEB-1")).unwrap(),
            Command::Tool("restore_task", json!({ "id": "WEB-1" }))
        );
        assert_eq!(
            parse_command(&argv("tasks|WEB|--archived")).unwrap(),
            Command::Tool("list_tasks", json!({ "project": "WEB", "archived": true }))
        );
        assert_eq!(
            parse_command(&argv("delete|WEB-1|--yes")).unwrap(),
            Command::Tool("delete_task", json!({ "id": "WEB-1" }))
        );
        assert!(parse_command(&argv("add|WEB")).is_err());
        assert!(parse_command(&argv("edit|WEB-1|--title")).is_err());
        assert!(parse_command(&argv("frobnicate")).is_err());
    }

    #[test]
    fn mcp_lists_tools_and_answers_calls() {
        let store = store();
        let init = handle_mcp(&store, &json!({ "jsonrpc": "2.0", "id": 1, "method": "initialize", "params": { "protocolVersion": "2025-06-18" } })).unwrap();
        assert_eq!(init["result"]["serverInfo"]["name"], "openboard");
        assert!(init["result"]["instructions"].as_str().unwrap().contains("WEB-12"));
        assert!(handle_mcp(&store, &json!({ "jsonrpc": "2.0", "method": "notifications/initialized" })).is_none());

        let list = handle_mcp(&store, &json!({ "jsonrpc": "2.0", "id": 2, "method": "tools/list" })).unwrap();
        let names: Vec<&str> =
            list["result"]["tools"].as_array().unwrap().iter().filter_map(|t| t["name"].as_str()).collect();
        assert_eq!(
            names,
            [
                "list_projects",
                "list_tasks",
                "next_task",
                "get_task",
                "search_tasks",
                "create_task",
                "create_tasks",
                "create_label",
                "create_module",
                "update_task",
                "claim_task",
                "release_task",
                "archive_task",
                "log_time",
                "list_time",
                "restore_task",
                "link_task",
                "unlink_task"
            ]
        );

        let created = handle_mcp(
            &store,
            &json!({ "jsonrpc": "2.0", "id": 3, "method": "tools/call",
            "params": { "name": "create_task", "arguments": { "project": "WEB", "title": "From MCP" } } }),
        )
        .unwrap();
        assert_eq!(created["result"]["isError"], false);
        assert!(created["result"]["content"][0]["text"].as_str().unwrap().contains("WEB-1"));

        let refused = handle_mcp(
            &store,
            &json!({ "jsonrpc": "2.0", "id": 4, "method": "tools/call",
            "params": { "name": "delete_task", "arguments": { "id": "WEB-1" } } }),
        )
        .unwrap();
        assert_eq!(refused["result"]["isError"], true);
        let bad = handle_mcp(
            &store,
            &json!({ "jsonrpc": "2.0", "id": 5, "method": "tools/call",
            "params": { "name": "update_task", "arguments": { "id": "WEB-1", "priority": "huge" } } }),
        )
        .unwrap();
        assert_eq!(bad["result"]["isError"], true);
        let unknown = handle_mcp(&store, &json!({ "jsonrpc": "2.0", "id": 6, "method": "resources/list" })).unwrap();
        assert_eq!(unknown["error"]["code"], -32601);
    }

    #[test]
    fn agents_link_unlink_and_filter_blocked_tasks() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "First" })).unwrap();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Second" })).unwrap();

        let cmd = parse_command(&["link".into(), "WEB-1".into(), "blocks".into(), "WEB-2".into()]).unwrap();
        let Command::Tool(tool, args) = cmd else { panic!("expected link_task") };
        let link = run(&store, tool, args).unwrap();
        assert_eq!(link["relation"], "blocks");
        assert_eq!(link["target"], "WEB-2");

        let ev =
            run(&store, "link_task", json!({ "id": "WEB-1", "kind": "evidence", "target": "https://example.com" }))
                .unwrap();
        assert_eq!(ev["kind"], "evidence");

        let blocked = run(&store, "list_tasks", json!({ "project": "WEB", "blocked": true })).unwrap();
        assert_eq!(blocked.as_array().unwrap().len(), 1);
        assert_eq!(blocked[0]["id"], "WEB-2");
        assert_eq!(blocked[0]["blocked"], true);

        let shown = run(&store, "get_task", json!({ "id": "WEB-2" })).unwrap();
        assert_eq!(shown["blocked"], true);
        assert_eq!(shown["links"][0]["relation"], "blocked_by");
        assert_eq!(shown["links"][0]["target"], "WEB-1");

        let unlink_id = link["id"].as_str().unwrap().to_string();
        run(&store, "unlink_task", json!({ "id": "WEB-2", "link_id": unlink_id })).unwrap();
        let blocked_after = run(&store, "list_tasks", json!({ "project": "WEB", "blocked": true })).unwrap();
        assert!(blocked_after.as_array().unwrap().is_empty());
    }

    #[test]
    fn agents_manage_parent_child_tasks() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Epic" })).unwrap();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Subtask", "parent": "WEB-1" })).unwrap();

        let shown = run(&store, "get_task", json!({ "id": "WEB-1" })).unwrap();
        assert_eq!(shown["subtasks"].as_array().unwrap().len(), 1);
        assert_eq!(shown["subtasks"][0]["id"], "WEB-2");

        let children = run(&store, "list_tasks", json!({ "project": "WEB", "parent": "WEB-1" })).unwrap();
        assert_eq!(children.as_array().unwrap().len(), 1);
        assert_eq!(children[0]["parent"], "WEB-1");

        run(&store, "update_task", json!({ "id": "WEB-2", "parent": "" })).unwrap();
        let after = run(&store, "get_task", json!({ "id": "WEB-1" })).unwrap();
        assert!(after["subtasks"].as_array().unwrap().is_empty());
    }

    #[test]
    fn time_tracking_logs_starts_and_stops_locally() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        store.create_project("Web".into()).unwrap();
        call(&store, "create_task", &json!({ "project": "WEB", "title": "Profile" })).unwrap();

        let logged =
            call(&store, "log_time", &json!({ "id": "WEB-1", "duration": "1h30m", "note": "Deep dive" })).unwrap();
        assert_eq!(logged["entry"]["seconds"], 5400);

        call(&store, "start_timer", &json!({ "id": "WEB-1", "note": "Fix" })).unwrap();
        let stopped = call(&store, "stop_timer", &json!({ "id": "WEB-1" })).unwrap();
        assert!(stopped["entry"]["seconds"].as_i64().unwrap() >= 1);

        let listed = call(&store, "list_time", &json!({ "id": "WEB-1" })).unwrap();
        assert_eq!(listed["entries"].as_array().unwrap().len(), 2);
        assert!(listed["total_seconds"].as_i64().unwrap() >= 5401);
    }

    #[test]
    fn history_records_actor_for_app_cli_and_mcp() {
        let store = store();
        let project = store.projects(false).unwrap().remove(0);
        let todo = store.lanes(project.id.clone()).unwrap().into_iter().find(|l| l.status == TaskStatus::Todo).unwrap();

        // App edits leave actor empty (meaning "you").
        let task = store.create_task(todo.id, "Initial".into(), false).unwrap();
        assert_eq!(store.task_history(task.id.clone()).unwrap()[0].actor, "");

        // MCP initialize captures clientInfo.name and attaches it to changes.
        let _ = handle_mcp(
            &store,
            &json!({
                "jsonrpc": "2.0", "id": 1, "method": "initialize",
                "params": { "protocolVersion": "2025-06-18", "clientInfo": { "name": "claude-code", "version": "1.0" } }
            }),
        );
        let _ = handle_mcp(
            &store,
            &json!({
                "jsonrpc": "2.0", "id": 2, "method": "tools/call",
                "params": { "name": "update_task", "arguments": { "id": "WEB-1", "title": "By MCP" } }
            }),
        );

        // CLI actor uses OPENBOARD_ACTOR when set, falling back to "cli".
        assert_eq!(crate::cli::cli_actor_from(None), "cli");
        assert_eq!(crate::cli::cli_actor_from(Some("  ".into())), "cli");
        assert_eq!(crate::cli::cli_actor_from(Some("codex".into())), "codex");

        store.set_actor(crate::cli::cli_actor_from(Some("codex".into())));
        let _ = call(&store, "update_task", &json!({ "id": "WEB-1", "title": "By CLI" })).unwrap();

        let history = store.task_history(task.id.clone()).unwrap();
        let summary: Vec<(&str, &str)> = history.iter().map(|c| (c.field.as_str(), c.actor.as_str())).collect();
        assert_eq!(summary, vec![("title", "codex"), ("title", "claude-code"), ("created", "")]);

        let shown = call(&store, "get_task", &json!({ "id": "WEB-1" })).unwrap();
        assert_eq!(shown["history"][0]["actor"], "codex");
        assert_eq!(shown["history"][1]["actor"], "claude-code");
        assert_eq!(shown["history"][2]["actor"], "");
    }

    #[test]
    fn next_task_picks_top_todo_by_priority_due_and_position() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        store.create_project("Web".into()).unwrap();

        // Empty board returns null
        assert_eq!(call(&store, "next_task", &json!({ "project": "WEB" })).unwrap(), Value::Null);

        // Backlog, doing, done tasks are ignored
        call(
            &store,
            "create_task",
            &json!({ "project": "WEB", "title": "Backlog urgent", "status": "backlog", "priority": "urgent" }),
        )
        .unwrap();
        call(
            &store,
            "create_task",
            &json!({ "project": "WEB", "title": "Doing urgent", "status": "doing", "priority": "urgent" }),
        )
        .unwrap();
        call(
            &store,
            "create_task",
            &json!({ "project": "WEB", "title": "Done urgent", "status": "done", "priority": "urgent" }),
        )
        .unwrap();
        assert_eq!(call(&store, "next_task", &json!({ "project": "WEB" })).unwrap(), Value::Null);

        // Priority wins over due date
        call(&store, "create_task", &json!({ "project": "WEB", "title": "Medium soon", "status": "todo", "priority": "medium", "due": "2026-01-01" })).unwrap();
        call(&store, "create_task", &json!({ "project": "WEB", "title": "High later", "status": "todo", "priority": "high", "due": "2026-12-31" })).unwrap();
        call(&store, "create_task", &json!({ "project": "WEB", "title": "High earlier", "status": "todo", "priority": "high", "due": "2026-06-01" })).unwrap();

        let next = call(&store, "next_task", &json!({ "project": "WEB" })).unwrap();
        assert_eq!(next["title"], "High earlier");

        // Works across all projects when project is omitted
        let any = call(&store, "next_task", &json!({})).unwrap();
        assert_eq!(any["title"], "High earlier");

        // CLI parses `openboard next WEB --label Bug`
        let parsed = parse_command(&["next".into(), "WEB".into(), "--label".into(), "Bug".into()]).unwrap();
        assert_eq!(parsed, Command::Tool("next_task", json!({ "project": "WEB", "label": "Bug" })));
    }

    #[test]
    fn agents_can_create_labels_modules_and_batch_tasks() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        store.create_project("Web".into()).unwrap();

        let label =
            call(&store, "create_label", &json!({ "project": "WEB", "name": "Perf", "color": "orange" })).unwrap();
        assert_eq!(label["name"], "Perf");
        assert_eq!(label["color"], "orange");

        let module =
            call(&store, "create_module", &json!({ "project": "WEB", "name": "Checkout", "description": "Cart flow" }))
                .unwrap();
        assert_eq!(module["name"], "Checkout");

        let batch = call(
            &store,
            "create_tasks",
            &json!({
                "project": "WEB",
                "tasks": [
                    { "title": "Profile bundle", "labels": ["Perf"], "module": "Checkout", "priority": "high" },
                    { "title": "Lazy load chart", "status": "backlog" }
                ]
            }),
        )
        .unwrap();
        let list = batch.as_array().unwrap();
        assert_eq!(list.len(), 2);
        assert_eq!(list[0]["id"], "WEB-1");
        assert_eq!(list[0]["module"], "Checkout");
        assert_eq!(list[1]["id"], "WEB-2");
        assert_eq!(list[1]["status"], "backlog");
    }

    #[test]
    fn agents_link_and_clear_git_commits() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Release" })).unwrap();
        let edited = run(&store, "update_task", json!({ "id": "WEB-1", "commit": "0123456789abcdef" })).unwrap();
        assert_eq!(edited["commit"], "0123456789abcdef");
        let cleared = run(&store, "update_task", json!({ "id": "WEB-1", "commit": "" })).unwrap();
        assert!(cleared.get("commit").is_none());
    }
}
