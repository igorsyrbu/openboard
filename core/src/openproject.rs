//! Two-way sync with an OpenProject server (`openboard op …`).
//!
//! What syncs: every open work package assigned to you comes in, into a local project per
//! OpenProject project, and tasks carrying the sync label (default "OpenProject") in a linked project
//! go out as new work packages assigned to you. After that, each linked pair syncs field by field
//! against `base`, the value both sides agreed on at the last sync: a field only one side changed
//! takes that side's value; a field both changed goes to the side changed last, and the losing
//! value is written to the task's history. Time logged locally is sent as time entries; your time
//! entries on linked work packages come back.
//!
//! OpenProject's workflow decides which status may follow which. A lane move the workflow doesn't
//! allow is not sent: the card goes back to the lane of the server's status and history says why.
//!
//! The sync logic talks to the server through [`Remote`], so it is tested against [`fake::Server`];
//! the HTTPS client is `openproject_http.rs`, built with the `openproject` feature.

use std::collections::{HashMap, HashSet};

use rusqlite::{Connection, OptionalExtension, params};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

use crate::db;
use crate::error::CoreError;
use crate::model::{Lane, NewProject, Priority, TaskItem, TaskKind, TaskStatus, TimeEntry, format_minutes};
use crate::store::ProjectStore;

// MARK: What the server holds

/// The synced fields of a work package, in OpenProject's terms (ids for status, priority, and type).
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Fields {
    pub subject: String,
    pub description: String,
    pub status: i64,
    pub priority: i64,
    #[serde(rename = "type")]
    pub kind: i64,
    pub due: Option<String>,
    /// Estimated time in minutes.
    pub estimate: Option<i64>,
    /// The parent work package's id.
    pub parent: Option<i64>,
}

pub const FIELDS: [&str; 8] = ["subject", "description", "status", "priority", "type", "due", "estimate", "parent"];

impl Fields {
    fn get(&self, key: &str) -> Value {
        serde_json::to_value(self).ok().and_then(|value| value.get(key).cloned()).unwrap_or(Value::Null)
    }

    fn set(&mut self, key: &str, value: Value) {
        if let Ok(mut all) = serde_json::to_value(&*self) {
            all[key] = value;
            if let Ok(fields) = serde_json::from_value(all) {
                *self = fields;
            }
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WorkPackage {
    pub id: i64,
    pub lock_version: i64,
    pub project: i64,
    /// Last change on the server, Unix milliseconds.
    pub updated_at: i64,
    pub fields: Fields,
    /// Who it is assigned to, by name; shown on the card, never sent back.
    pub assignee: Option<String>,
}

/// A status, priority, or type.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Named {
    pub id: i64,
    pub name: String,
    pub closed: bool,
    pub default: bool,
    pub position: i64,
}

#[derive(Debug, Clone, Default)]
pub struct Catalog {
    pub me: i64,
    pub statuses: Vec<Named>,
    pub priorities: Vec<Named>,
    pub types: Vec<Named>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RemoteProject {
    pub id: i64,
    pub identifier: String,
    pub name: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RemoteTime {
    pub id: i64,
    pub work_package: i64,
    pub spent_on: String,
    pub minutes: i64,
    pub comment: String,
}

/// The server, as the sync needs it.
pub trait Remote {
    fn catalog(&self) -> Result<Catalog, CoreError>;
    /// Open work packages assigned to the token's user.
    fn assigned_open(&self) -> Result<Vec<WorkPackage>, CoreError>;
    /// These work packages; ones that are gone or hidden are left out.
    fn work_packages(&self, ids: &[i64]) -> Result<Vec<WorkPackage>, CoreError>;
    /// A project by id or identifier.
    fn project(&self, id_or_identifier: &str) -> Result<RemoteProject, CoreError>;
    /// The statuses the workflow allows this work package to move to (its own included).
    fn allowed_statuses(&self, work_package: &WorkPackage) -> Result<Vec<i64>, CoreError>;
    /// Sends only the `changed` fields of `fields`.
    fn update(&self, work_package: &WorkPackage, fields: &Fields, changed: &[&str]) -> Result<WorkPackage, CoreError>;
    /// Creates a work package assigned to the token's user.
    fn create(&self, project: i64, fields: &Fields) -> Result<WorkPackage, CoreError>;
    /// The token user's time entries on these work packages.
    fn time_entries(&self, work_packages: &[i64]) -> Result<Vec<RemoteTime>, CoreError>;
    fn log_time(&self, work_package: i64, spent_on: &str, minutes: i64, comment: &str) -> Result<i64, CoreError>;
    /// Who last changed this work package on the server, by name, if the server says.
    fn last_editor(&self, _work_package: i64) -> Option<String> {
        None
    }
}

// MARK: Settings

/// `~/.config/openboard/openproject.json`. The token stays in its own file, which this one names.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Settings {
    pub url: String,
    pub token_file: String,
    #[serde(default = "default_label")]
    pub label: String,
    /// Take in every work package you can see, not only the open ones assigned to you.
    #[serde(default)]
    pub everyone: bool,
    /// The server's address on the office network (like `10.0.0.20`), used when its name doesn't
    /// resolve, as when a VPN that serves the name is off. The certificate is still checked by name.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub lan_address: String,
}

fn default_label() -> String {
    "OpenProject".into()
}

pub fn settings_path() -> std::path::PathBuf {
    let home = std::env::var("HOME").map(std::path::PathBuf::from).unwrap_or_default();
    std::env::var("XDG_CONFIG_HOME")
        .ok()
        .map(std::path::PathBuf::from)
        .filter(|path| path.is_absolute())
        .unwrap_or_else(|| home.join(".config"))
        .join("openboard/openproject.json")
}

pub fn expand_home(path: &str) -> String {
    match path.strip_prefix("~/") {
        Some(rest) => format!("{}/{rest}", std::env::var("HOME").unwrap_or_default()),
        None => path.to_string(),
    }
}

impl Settings {
    pub fn load() -> Result<Self, CoreError> {
        let path = settings_path();
        let text = std::fs::read_to_string(&path).map_err(|_| {
            CoreError::invalid(format!(
                "OpenProject is not set up ({} is missing). Run `openboard op setup --url https://… --token-file ~/…`.",
                path.display()
            ))
        })?;
        serde_json::from_str(&text).map_err(|error| CoreError::invalid(format!("{}: {error}", path.display())))
    }

    pub fn save(&self) -> Result<(), CoreError> {
        let path = settings_path();
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        std::fs::write(&path, serde_json::to_string_pretty(self).unwrap_or_default())?;
        Ok(())
    }

    /// Where a pasted token is kept: beside the settings, readable only by you.
    pub fn default_token_file() -> std::path::PathBuf {
        settings_path().with_file_name("openproject-token")
    }

    /// Writes `token` to the default token file (mode 600) and points `token_file` at it.
    pub fn save_token(&mut self, token: &str) -> Result<(), CoreError> {
        let path = Self::default_token_file();
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        #[cfg(unix)]
        {
            use std::io::Write;
            use std::os::unix::fs::OpenOptionsExt;
            let mut file =
                std::fs::OpenOptions::new().write(true).create(true).truncate(true).mode(0o600).open(&path)?;
            file.write_all(token.trim().as_bytes())?;
        }
        #[cfg(not(unix))]
        std::fs::write(&path, token.trim())?;
        self.token_file = path.to_string_lossy().into_owned();
        Ok(())
    }

    pub fn token(&self) -> Result<String, CoreError> {
        let path = expand_home(&self.token_file);
        let token = std::fs::read_to_string(&path)
            .map_err(|error| CoreError::invalid(format!("Can't read the OpenProject token at {path}: {error}")))?;
        let token = token.trim().to_string();
        if token.is_empty() { Err(CoreError::invalid(format!("The token file {path} is empty."))) } else { Ok(token) }
    }
}

// MARK: Mapping between lanes, priorities, types and the server's

fn lower(text: &str) -> String {
    // Turkish dotted capital I lowercases to i plus a combining dot; drop the dot so "İptal" reads "iptal".
    text.to_lowercase().replace('\u{307}', "")
}

fn has_any(name: &str, words: &[&str]) -> bool {
    let name = lower(name);
    words.iter().any(|word| name.contains(word))
}

const DOING_WORDS: [&str; 5] = ["progress", "devam", "işlem", "doing", "çalış"];
const WAITING_WORDS: [&str; 4] = ["hold", "bekle", "backlog", "later"];
// Servers may leave `isClosed` off a status named "Closed", so the name counts too.
const DONE_WORDS: [&str; 5] = ["closed", "kapal", "done", "bitti", "tamam"];
// Cancelled work lands in Done too, but a card moved to Done goes out as completed, not cancelled.
const CANCELLED_WORDS: [&str; 4] = ["iptal", "reject", "cancel", "wontfix"];

/// The lane a server status lands in: a lane with the status's name, else by kind of status.
pub fn lane_for_status(status: i64, catalog: &Catalog, lanes: &[Lane]) -> Option<String> {
    let named = catalog.statuses.iter().find(|s| s.id == status);
    if let Some(named) = named
        && let Some(lane) = lanes.iter().find(|lane| lower(&lane.name) == lower(&named.name))
    {
        return Some(lane.id.clone());
    }
    let wanted = match named {
        Some(s) if has_any(&s.name, &WAITING_WORDS) && !s.closed => TaskStatus::Backlog,
        Some(s) => lane_kind(s),
        None => TaskStatus::Todo,
    };
    let first = |status| lanes.iter().find(|lane| lane.status == status).map(|lane| lane.id.clone());
    first(wanted).or_else(|| first(TaskStatus::Todo)).or_else(|| lanes.first().map(|lane| lane.id.clone()))
}

/// What a lane named after this status means on the board: Done, In Progress, or To Do.
fn lane_kind(status: &Named) -> TaskStatus {
    if status.closed || has_any(&status.name, &DONE_WORDS) || has_any(&status.name, &CANCELLED_WORDS) {
        TaskStatus::Done
    } else if has_any(&status.name, &DOING_WORDS) {
        TaskStatus::Doing
    } else {
        TaskStatus::Todo
    }
}

/// The server status a lane stands for: one with the lane's name, else by the lane's status.
pub fn status_for_lane(lane: &Lane, catalog: &Catalog) -> i64 {
    let statuses = &catalog.statuses;
    if let Some(s) = statuses.iter().find(|s| lower(&s.name) == lower(&lane.name)) {
        return s.id;
    }
    let default = statuses.iter().find(|s| s.default).or(statuses.first()).map_or(0, |s| s.id);
    let found = match lane.status {
        TaskStatus::Done => {
            statuses.iter().find(|s| has_any(&s.name, &DONE_WORDS)).or_else(|| statuses.iter().find(|s| s.closed))
        }
        TaskStatus::Doing => statuses.iter().find(|s| !s.closed && has_any(&s.name, &DOING_WORDS)),
        TaskStatus::Backlog | TaskStatus::Todo => None,
    };
    found.map_or(default, |s| s.id)
}

fn by_position(list: &[Named]) -> Vec<&Named> {
    let mut sorted: Vec<&Named> = list.iter().collect();
    sorted.sort_by_key(|n| (n.position, n.id));
    sorted
}

/// Server priorities run low to high by position: the lowest is Low, the default is no priority,
/// the ones above it High, the highest Urgent.
pub fn local_priority(id: i64, catalog: &Catalog) -> Priority {
    let sorted = by_position(&catalog.priorities);
    let Some(index) = sorted.iter().position(|p| p.id == id) else { return Priority::NoPriority };
    let default = sorted.iter().position(|p| p.default).unwrap_or(sorted.len() / 2);
    match index {
        i if i == default => Priority::NoPriority,
        i if i < default => Priority::Low,
        i if i + 1 == sorted.len() && i > default + 1 => Priority::Urgent,
        _ => Priority::High,
    }
}

pub fn remote_priority(priority: Priority, catalog: &Catalog) -> i64 {
    let sorted = by_position(&catalog.priorities);
    let Some(last) = sorted.len().checked_sub(1) else { return 0 };
    let default = sorted.iter().position(|p| p.default).unwrap_or(sorted.len() / 2);
    let index = match priority {
        Priority::NoPriority | Priority::Medium => default,
        Priority::Low => default.saturating_sub(1),
        Priority::High => (default + 1).min(last),
        Priority::Urgent => last,
    };
    sorted[index].id
}

pub fn local_kind(id: i64, catalog: &Catalog) -> TaskKind {
    let name = catalog.types.iter().find(|t| t.id == id).map(|t| t.name.as_str()).unwrap_or("");
    if has_any(name, &["bug", "hata"]) {
        TaskKind::Bug
    } else if has_any(name, &["feature", "özellik", "epic", "story"]) {
        TaskKind::Feature
    } else if has_any(name, &["improvement", "iyileştir"]) {
        TaskKind::Improvement
    } else {
        TaskKind::Task
    }
}

pub fn remote_kind(kind: TaskKind, catalog: &Catalog) -> i64 {
    let named = |words: &[&str]| catalog.types.iter().find(|t| has_any(&t.name, words)).map(|t| t.id);
    let task = named(&["task", "görev"]).or_else(|| catalog.types.iter().find(|t| t.default).map(|t| t.id));
    match kind {
        TaskKind::Bug => named(&["bug", "hata"]),
        TaskKind::Feature => named(&["feature", "özellik"]),
        TaskKind::Improvement => named(&["improvement", "iyileştir"]).or_else(|| named(&["feature", "özellik"])),
        TaskKind::Task => None,
    }
    .or(task)
    .or_else(|| catalog.types.first().map(|t| t.id))
    .unwrap_or(0)
}

/// Prefers `base`, then `remote`, when either already means what the task holds, so a value that
/// several server values share (two lanes on one status) doesn't count as a change.
fn sticky(base: Option<i64>, remote: Option<i64>, holds: impl Fn(i64) -> bool, fallback: impl FnOnce() -> i64) -> i64 {
    match (base, remote) {
        (Some(base), _) if holds(base) => base,
        (_, Some(remote)) if holds(remote) => remote,
        _ => fallback(),
    }
}

/// The task's fields in the server's terms.
struct LocalView<'a> {
    catalog: &'a Catalog,
    lanes: &'a [Lane],
    /// Local task id → work package id.
    remote_of: &'a HashMap<String, i64>,
}

impl LocalView<'_> {
    fn fields(&self, task: &TaskItem, base: Option<&Fields>, remote: Option<&Fields>) -> Fields {
        let (catalog, lanes) = (self.catalog, self.lanes);
        let lane = lanes.iter().find(|lane| lane.id == task.lane_id);
        let status = match lane {
            Some(lane) => sticky(
                base.map(|b| b.status),
                remote.map(|r| r.status),
                |s| lane_for_status(s, catalog, lanes).as_deref() == Some(lane.id.as_str()),
                || status_for_lane(lane, catalog),
            ),
            None => remote.map_or(0, |r| r.status),
        };
        let priority = sticky(
            base.map(|b| b.priority),
            remote.map(|r| r.priority),
            |p| local_priority(p, catalog) == task.priority,
            || remote_priority(task.priority, catalog),
        );
        let kind = sticky(
            base.map(|b| b.kind),
            remote.map(|r| r.kind),
            |k| local_kind(k, catalog) == task.kind,
            || remote_kind(task.kind, catalog),
        );
        // A parent this store doesn't hold (not assigned to you) is left as the server has it.
        let known = |id: i64| self.remote_of.values().any(|&linked| linked == id);
        let parent = match task.parent_id.as_ref().and_then(|id| self.remote_of.get(id)) {
            Some(&id) => Some(id),
            None => remote.and_then(|r| r.parent).filter(|&id| !known(id)),
        };
        Fields {
            subject: task.title.clone(),
            description: task.notes.clone(),
            status,
            priority,
            kind,
            due: task.due_date.clone(),
            estimate: task.estimate_minutes,
            parent,
        }
    }
}

// MARK: Three-way merge

#[derive(Debug, Default, PartialEq, Eq)]
pub struct Merge {
    /// What both sides should hold after the sync.
    pub result: Fields,
    pub to_local: Vec<&'static str>,
    pub to_remote: Vec<&'static str>,
    /// Fields both sides changed, and the value that lost.
    pub conflicts: Vec<(&'static str, Value)>,
}

/// Field by field: unchanged on one side takes the other side's value; changed on both goes to
/// the side changed last (`remote_newer`).
pub fn merge(base: &Fields, local: &Fields, remote: &Fields, remote_newer: bool) -> Merge {
    let mut out = Merge { result: base.clone(), ..Merge::default() };
    for key in FIELDS {
        let (b, l, r) = (base.get(key), local.get(key), remote.get(key));
        if l == r {
            out.result.set(key, l);
        } else if l == b {
            out.result.set(key, r);
            out.to_local.push(key);
        } else if r == b {
            out.result.set(key, l);
            out.to_remote.push(key);
        } else if remote_newer {
            out.result.set(key, r);
            out.to_local.push(key);
            out.conflicts.push((key, l));
        } else {
            out.result.set(key, l);
            out.to_remote.push(key);
            out.conflicts.push((key, r));
        }
    }
    out
}

// MARK: Sync state in the store

struct Link {
    task_id: String,
    remote_id: i64,
    base: Fields,
    synced_at: i64,
}

fn links(conn: &Connection) -> Result<Vec<Link>, CoreError> {
    let mut statement = conn.prepare("SELECT task_id, remote_id, base, synced_at FROM remote_task")?;
    let rows = statement.query_map([], |row| {
        Ok(Link {
            task_id: row.get(0)?,
            remote_id: row.get(1)?,
            base: serde_json::from_str(&row.get::<_, String>(2)?).unwrap_or_default(),
            synced_at: row.get::<_, Option<i64>>(3)?.unwrap_or(0),
        })
    })?;
    Ok(rows.collect::<Result<_, _>>()?)
}

fn save_link(conn: &Connection, task_id: &str, wp: &WorkPackage, base: &Fields) -> Result<(), CoreError> {
    conn.execute(
        "INSERT INTO remote_task (task_id, remote_id, lock_version, base, synced_at) VALUES (?1, ?2, ?3, ?4, ?5)
         ON CONFLICT (task_id) DO UPDATE SET remote_id = excluded.remote_id, lock_version = excluded.lock_version,
             base = excluded.base, synced_at = excluded.synced_at",
        params![task_id, wp.id, wp.lock_version, serde_json::to_string(base).unwrap_or_default(), db::now_millis()],
    )?;
    Ok(())
}

/// Local project id → OpenProject project id.
fn project_links(conn: &Connection) -> Result<HashMap<String, i64>, CoreError> {
    let mut statement = conn.prepare("SELECT project_id, remote_id FROM remote_project")?;
    let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub fn link_project(store: &ProjectStore, project_id: &str, remote: i64) -> Result<(), CoreError> {
    let conn = store.connection();
    conn.execute(
        "INSERT INTO remote_project (project_id, remote_id) VALUES (?1, ?2)
         ON CONFLICT (project_id) DO UPDATE SET remote_id = excluded.remote_id",
        params![project_id, remote],
    )
    .map_err(|error| match error {
        rusqlite::Error::SqliteFailure(_, _) => {
            CoreError::invalid(format!("OpenProject project {remote} is already linked to another project."))
        }
        other => other.into(),
    })?;
    Ok(())
}

/// Local project id → OpenProject project id, for the settings page.
pub fn linked_projects(store: &ProjectStore) -> Result<HashMap<String, i64>, CoreError> {
    project_links(&store.connection())
}

pub fn unlink_project(store: &ProjectStore, project_id: &str) -> Result<(), CoreError> {
    let conn = store.connection();
    conn.execute("DELETE FROM remote_project WHERE project_id = ?1", [project_id])?;
    Ok(())
}

/// The newest local change to a task, Unix milliseconds.
/// Whether the task changed lane here after `since`.
fn moved_since(conn: &Connection, task_id: &str, since: i64) -> Result<bool, CoreError> {
    Ok(conn
        .query_row(
            "SELECT 1 FROM task_change WHERE task_id = ?1 AND field = 'status' AND actor = '' AND at > ?2 LIMIT 1",
            params![task_id, since],
            |_| Ok(()),
        )
        .optional()?
        .is_some())
}

fn last_local_change(conn: &Connection, task_id: &str) -> Result<i64, CoreError> {
    Ok(conn
        .query_row("SELECT max(at) FROM task_change WHERE task_id = ?1 AND actor = ''", [task_id], |row| {
            row.get::<_, Option<i64>>(0)
        })
        .optional()?
        .flatten()
        .unwrap_or(0))
}

fn record(conn: &Connection, task_id: &str, field: &str, old: &str, new: &str) -> Result<(), CoreError> {
    db::record_change(
        conn,
        &crate::model::TaskChange {
            task_id: task_id.into(),
            at: db::now_millis(),
            field: field.into(),
            old_value: old.into(),
            new_value: new.into(),
            actor: String::new(),
        },
    )
}

/// What sync sent to the server for a task, as a history entry.
fn record_sent(conn: &Connection, task_id: &str, what: &str) -> Result<(), CoreError> {
    db::record_change(
        conn,
        &crate::model::TaskChange {
            task_id: task_id.into(),
            at: db::now_millis(),
            field: "sent".into(),
            old_value: String::new(),
            new_value: what.into(),
            actor: "OpenBoard → OpenProject".into(),
        },
    )
}

/// A synced field as the history names it.
fn field_name(key: &str) -> &str {
    match key {
        "subject" => "title",
        "description" => "notes",
        "due" => "due date",
        "kind" => "type",
        other => other,
    }
}

// MARK: Sync

#[derive(Debug, Default, Serialize, PartialEq, Eq)]
pub struct Report {
    pub pulled_new: u32,
    pub pushed_new: u32,
    pub updated_here: u32,
    pub updated_there: u32,
    pub time_sent: u32,
    pub time_received: u32,
    pub conflicts: Vec<String>,
    /// Lane moves the server's workflow refused.
    pub workflow: Vec<String>,
    /// Labeled tasks in projects with no OpenProject project linked.
    pub unlinked: Vec<String>,
    pub errors: Vec<String>,
}

struct Sync<'a, R: Remote> {
    store: &'a ProjectStore,
    remote: &'a R,
    catalog: Catalog,
    settings: &'a Settings,
    report: Report,
}

fn status_name(catalog: &Catalog, id: i64) -> String {
    catalog.statuses.iter().find(|s| s.id == id).map_or_else(|| id.to_string(), |s| s.name.clone())
}

pub fn sync(store: &ProjectStore, remote: &impl Remote, settings: &Settings) -> Result<Report, CoreError> {
    let catalog = remote.catalog()?;
    let mut run = Sync { store, remote, catalog, settings, report: Report::default() };
    // What sync writes here is OpenProject's doing; reconcile names the person where it can.
    db::with_actor("OpenProject", || run.pull_new().and_then(|_| run.reconcile()))?;
    run.push_new()?;
    run.time()?;
    Ok(run.report)
}

impl<R: Remote> Sync<'_, R> {
    fn remote_of(&self) -> Result<HashMap<String, i64>, CoreError> {
        Ok(links(&self.store.connection())?.into_iter().map(|l| (l.task_id, l.remote_id)).collect())
    }

    fn task_name(&self, task: &TaskItem) -> String {
        let key = self
            .store
            .projects(true)
            .ok()
            .and_then(|projects| projects.into_iter().find(|p| p.id == task.project_id).map(|p| p.key));
        format!("{}-{}", key.unwrap_or_default(), task.number)
    }

    /// The local project for a server project: linked before, or made now.
    fn local_project(&self, remote_project: i64) -> Result<String, CoreError> {
        let linked = project_links(&self.store.connection())?;
        if let Some((local, _)) = linked.iter().find(|(_, r)| **r == remote_project) {
            return Ok(local.clone());
        }
        let info = self.remote.project(&remote_project.to_string())?;
        let project = self.store.create_project_from(NewProject::named(info.name))?;
        link_project(self.store, &project.id, remote_project)?;
        Ok(project.id)
    }

    fn sync_label(&self, project_id: &str) -> Result<String, CoreError> {
        let wanted = self.settings.label.trim();
        let labels = self.store.labels(project_id.to_string())?;
        if let Some(label) = labels.iter().find(|l| l.name.eq_ignore_ascii_case(wanted)) {
            return Ok(label.id.clone());
        }
        Ok(self.store.create_label(project_id.to_string(), wanted.to_string(), "blue".into())?.id)
    }

    /// Writes `keys` of `fields` into the task, as edits the history keeps.
    fn apply(
        &self,
        task: &TaskItem,
        fields: &Fields,
        keys: &[&str],
        remote_of: &HashMap<String, i64>,
    ) -> Result<TaskItem, CoreError> {
        let catalog = &self.catalog;
        let mut edited = task.clone();
        for &key in keys {
            match key {
                "subject" => edited.title = fields.subject.clone(),
                "description" => edited.notes = fields.description.clone(),
                "priority" => edited.priority = local_priority(fields.priority, catalog),
                "type" => edited.kind = local_kind(fields.kind, catalog),
                "due" => edited.due_date = fields.due.clone(),
                "estimate" => edited.estimate_minutes = fields.estimate,
                "parent" => {
                    edited.parent_id = fields
                        .parent
                        .and_then(|wp| remote_of.iter().find(|(_, r)| **r == wp).map(|(local, _)| local.clone()))
                }
                _ => {}
            }
        }
        if edited.title.trim().is_empty() {
            edited.title = format!("#{}", remote_of.get(&task.id).copied().unwrap_or_default());
        }
        let mut saved = if edited != *task { self.store.update_task(edited)? } else { edited };
        if keys.contains(&"status") {
            let lanes = self.store.lanes(saved.project_id.clone())?;
            if let Some(lane) = lane_for_status(fields.status, catalog, &lanes)
                && lane != saved.lane_id
            {
                saved = self.store.move_task(saved.id.clone(), lane, 0)?;
            }
        }
        Ok(saved)
    }

    /// Open work packages assigned to you that no task stands for yet become tasks.
    fn pull_new(&mut self) -> Result<(), CoreError> {
        let assigned = self.remote.assigned_open()?;
        let known: HashSet<i64> = self.remote_of()?.values().copied().collect();
        let mut made = Vec::new();
        for wp in assigned.iter().filter(|wp| !known.contains(&wp.id)) {
            let project_id = self.local_project(wp.project)?;
            let lanes = self.store.lanes(project_id.clone())?;
            let lane = lane_for_status(wp.fields.status, &self.catalog, &lanes)
                .ok_or_else(|| CoreError::invalid("A project without lanes can't take work packages."))?;
            let title =
                if wp.fields.subject.trim().is_empty() { format!("#{}", wp.id) } else { wp.fields.subject.clone() };
            let task = self.store.create_task(lane, title, false)?;
            let label = self.sync_label(&project_id)?;
            self.store.set_task_labels(task.id.clone(), vec![label])?;
            let empty = HashMap::new();
            let task = self.store.task(task.id)?;
            let keys = ["description", "priority", "type", "due", "estimate"];
            let task = self.apply(&task, &wp.fields, &keys, &empty)?;
            save_link(&self.store.connection(), &task.id, wp, &wp.fields)?;
            made.push((task.id, wp.clone()));
            self.report.pulled_new += 1;
        }
        // Parents once every new task exists: a child may come before its parent.
        let remote_of = self.remote_of()?;
        for (task_id, wp) in made.iter().filter(|(_, wp)| wp.fields.parent.is_some()) {
            let task = self.store.task(task_id.clone())?;
            if let Err(error) = self.apply(&task, &wp.fields, &["parent"], &remote_of) {
                self.report.errors.push(format!("#{}: {error}", wp.id));
            }
        }
        Ok(())
    }

    fn reconcile(&mut self) -> Result<(), CoreError> {
        let all = links(&self.store.connection())?;
        let ids: Vec<i64> = all.iter().map(|l| l.remote_id).collect();
        let fetched: HashMap<i64, WorkPackage> =
            self.remote.work_packages(&ids)?.into_iter().map(|wp| (wp.id, wp)).collect();
        let remote_of: HashMap<String, i64> = all.iter().map(|l| (l.task_id.clone(), l.remote_id)).collect();
        for link in &all {
            let Some(wp) = fetched.get(&link.remote_id) else {
                // Deleted on the server, or no longer visible to you: the task stays, unlinked, and
                // loses the sync label so the next sync doesn't make it again.
                if let Ok(task) = self.store.task(link.task_id.clone()) {
                    let label = self.sync_label(&task.project_id)?;
                    let kept: Vec<String> = task.label_ids.into_iter().filter(|id| *id != label).collect();
                    self.store.set_task_labels(task.id, kept)?;
                }
                let conn = self.store.connection();
                conn.execute("DELETE FROM remote_task WHERE task_id = ?1", [&link.task_id])?;
                record(&conn, &link.task_id, "OpenProject", &format!("#{}", link.remote_id), "gone from the server")?;
                continue;
            };
            if let Err(error) = self.reconcile_one(link, wp, &remote_of) {
                self.report.errors.push(format!("#{}: {error}", wp.id));
            }
        }
        self.people_and_headings(&all, &fetched)?;
        self.mirror_lanes()
    }

    /// A linked project's board shows the server statuses its work is in, by the same names and in the
    /// server's order, each card in its status's lane. Default lanes left empty by that go; lanes you
    /// made stay.
    fn mirror_lanes(&mut self) -> Result<(), CoreError> {
        let mut by_project: HashMap<String, Vec<(String, i64)>> = HashMap::new();
        let all = links(&self.store.connection())?;
        for link in all {
            let Ok(task) = self.store.task(link.task_id.clone()) else { continue };
            if task.archived_at.is_none() {
                by_project.entry(task.project_id).or_default().push((task.id, link.base.status));
            }
        }
        for (project_id, tasks) in by_project {
            let mut used: Vec<&Named> =
                self.catalog.statuses.iter().filter(|s| tasks.iter().any(|(_, status)| *status == s.id)).collect();
            used.sort_by_key(|s| s.position);
            let mut lanes = self.store.lanes(project_id.clone())?;
            for status in &used {
                let same =
                    lanes.iter().find(|l| l.status != TaskStatus::Backlog && lower(&l.name) == lower(&status.name));
                if let Some(lane) = same.filter(|l| l.name != status.name) {
                    // "In Progress" here, "In progress" there: spelled as the server spells it.
                    self.store.rename_lane(lane.id.clone(), status.name.clone())?;
                    lanes = self.store.lanes(project_id.clone())?;
                } else if same.is_none() {
                    self.store.create_lane(project_id.clone(), status.name.clone(), lane_kind(status))?;
                    lanes = self.store.lanes(project_id.clone())?;
                }
            }
            let board: Vec<&Lane> = lanes.iter().filter(|l| l.status != TaskStatus::Backlog).collect();
            for (task_id, status) in &tasks {
                let Some(named) = self.catalog.statuses.iter().find(|s| s.id == *status) else { continue };
                let Some(lane) = board.iter().find(|l| lower(&l.name) == lower(&named.name)) else { continue };
                // A card already in a lane that stands for its status (one you made, like "Review") stays.
                let here = self.store.task(task_id.clone())?.lane_id;
                let fits = lanes.iter().find(|l| l.id == here).is_some_and(|l| {
                    !db::DEFAULT_LANES.iter().any(|(name, _)| *name == l.name)
                        && status_for_lane(l, &self.catalog) == *status
                });
                if here != lane.id && !fits {
                    let end = db::task_ids_in_lane(&self.store.connection(), &lane.id)?.len() as u32;
                    self.store.move_task(task_id.clone(), lane.id.clone(), end)?;
                }
            }
            let order: Vec<String> = used
                .iter()
                .filter_map(|s| board.iter().find(|l| lower(&l.name) == lower(&s.name)).map(|l| l.id.clone()))
                .collect();
            // The server's lanes lead the board, in its order; lanes you made follow.
            let current: Vec<String> = board.iter().take(order.len()).map(|l| l.id.clone()).collect();
            if current != order {
                for (index, id) in order.iter().enumerate() {
                    self.store.move_lane(id.clone(), index as u32)?;
                }
            }
            let Some(keep) = order.first() else { continue };
            for lane in &board {
                let default = db::DEFAULT_LANES.iter().any(|(name, _)| *name == lane.name);
                // Only once a server status stands in for it: a project with nothing closed yet keeps Done.
                let replaced = used.iter().any(|s| lane_kind(s) == lane.status);
                // Counted first: the store's lock must be let go before delete_lane takes it.
                let empty = db::task_ids_in_lane(&self.store.connection(), &lane.id)?.is_empty();
                if default && replaced && empty && !order.contains(&lane.id) {
                    self.store.delete_lane(lane.id.clone(), keep.clone())?;
                }
            }
        }
        Ok(())
    }

    /// What the server knows about each card that OpenBoard has no field for: who it is assigned to, as an
    /// "@Name" label, and the top summary task above it, as its module. Both follow the server only.
    fn people_and_headings(&mut self, links: &[Link], fetched: &HashMap<i64, WorkPackage>) -> Result<(), CoreError> {
        let parents: HashSet<i64> = fetched.values().filter_map(|wp| wp.fields.parent).collect();
        for link in links {
            let Some(wp) = fetched.get(&link.remote_id) else { continue };
            let mut root = wp;
            // Bounded, in case the server ever hands back a parent loop.
            for _ in 0..32 {
                match root.fields.parent.and_then(|id| fetched.get(&id)) {
                    Some(parent) => root = parent,
                    None => break,
                }
            }
            let heading = Some(root.fields.subject.trim())
                .filter(|name| !name.is_empty() && (root.id != wp.id || parents.contains(&wp.id)));
            let Ok(mut task) = self.store.task(link.task_id.clone()) else { continue };
            let module = match heading {
                Some(name) => Some(self.module_named(&task.project_id, name)?),
                None => None,
            };
            if task.module_id != module {
                task.module_id = module;
                task = self.store.update_task(task)?;
            }
            let people: HashSet<String> = self
                .store
                .labels(task.project_id.clone())?
                .into_iter()
                .filter(|label| label.name.starts_with('@'))
                .map(|label| label.id)
                .collect();
            let mut wanted: Vec<String> = task.label_ids.iter().filter(|id| !people.contains(*id)).cloned().collect();
            if let Some(name) = wp.assignee.as_deref().map(str::trim).filter(|n| !n.is_empty()) {
                wanted.push(self.label_named(&task.project_id, &format!("@{name}"))?);
            }
            if wanted.iter().collect::<HashSet<_>>() != task.label_ids.iter().collect::<HashSet<_>>() {
                self.store.set_task_labels(task.id, wanted)?;
            }
        }
        Ok(())
    }

    fn module_named(&self, project_id: &str, name: &str) -> Result<String, CoreError> {
        let modules = self.store.modules(project_id.to_string())?;
        if let Some(module) = modules.iter().find(|m| m.name == name) {
            return Ok(module.id.clone());
        }
        Ok(self.store.create_module(project_id.to_string(), name.to_string(), String::new())?.id)
    }

    fn label_named(&self, project_id: &str, name: &str) -> Result<String, CoreError> {
        let labels = self.store.labels(project_id.to_string())?;
        if let Some(label) = labels.iter().find(|l| l.name == name) {
            return Ok(label.id.clone());
        }
        // One color per person, the same in every project.
        let colors = crate::model::PROJECT_COLORS;
        let color =
            colors[name.bytes().fold(0usize, |sum, b| sum.wrapping_mul(31).wrapping_add(b as usize)) % colors.len()];
        Ok(self.store.create_label(project_id.to_string(), name.to_string(), color.into())?.id)
    }

    fn reconcile_one(
        &mut self,
        link: &Link,
        wp: &WorkPackage,
        remote_of: &HashMap<String, i64>,
    ) -> Result<(), CoreError> {
        let task = self.store.task(link.task_id.clone())?;
        let lanes = self.store.lanes(task.project_id.clone())?;
        let view = LocalView { catalog: &self.catalog, lanes: &lanes, remote_of };
        let mut local = view.fields(&task, Some(&link.base), Some(&wp.fields));
        // The lane is the only local trace of status: a card that hasn't moved since the last sync keeps
        // its status, even when the server's statuses were renamed or reflagged meanwhile.
        if !moved_since(&self.store.connection(), &task.id, link.synced_at)? {
            local.status = link.base.status;
        }
        let remote_newer = wp.updated_at > last_local_change(&self.store.connection(), &task.id)?;
        let mut merged = merge(&link.base, &local, &wp.fields, remote_newer);
        if merged.to_local.is_empty() && merged.to_remote.is_empty() {
            if merged.result != link.base {
                save_link(&self.store.connection(), &task.id, wp, &merged.result)?;
            }
            return Ok(());
        }
        let name = self.task_name(&task);
        for (key, lost) in &merged.conflicts {
            let winner = if merged.to_local.contains(key) { "OpenProject" } else { "OpenBoard" };
            self.report.conflicts.push(format!("{name} {key}: {winner} kept"));
            let lost = match lost {
                Value::String(text) => text.clone(),
                other => other.to_string(),
            };
            record(&self.store.connection(), &task.id, &format!("{key} (conflict, {winner} kept)"), &lost, "")?;
        }
        // The workflow may refuse the lane move: then the server's status stands, here too.
        if merged.to_remote.contains(&"status") {
            let allowed = self.remote.allowed_statuses(wp)?;
            if !allowed.contains(&merged.result.status) {
                let (from, to) =
                    (status_name(&self.catalog, wp.fields.status), status_name(&self.catalog, merged.result.status));
                self.report.workflow.push(format!("{name}: {from} → {to} not allowed"));
                record(&self.store.connection(), &task.id, "workflow", &to, &format!("not allowed from {from}"))?;
                merged.to_remote.retain(|key| *key != "status");
                merged.result.status = wp.fields.status;
                merged.to_local.push("status");
            }
        }
        if !merged.to_local.is_empty() {
            let actor =
                self.remote.last_editor(wp.id).map_or("OpenProject".into(), |who| format!("OpenProject · {who}"));
            db::with_actor(&actor, || self.apply(&task, &merged.result, &merged.to_local, remote_of))?;
            self.report.updated_here += 1;
        }
        let mut saved = wp.clone();
        if !merged.to_remote.is_empty() {
            saved = self.remote.update(wp, &merged.result, &merged.to_remote)?;
            record_sent(
                &self.store.connection(),
                &task.id,
                &merged.to_remote.iter().map(|k| field_name(k)).collect::<Vec<_>>().join(", "),
            )?;
            self.report.updated_there += 1;
        }
        save_link(&self.store.connection(), &task.id, &saved, &merged.result)?;
        Ok(())
    }

    /// Tasks with the sync label in a linked project, not yet on the server, are created there.
    fn push_new(&mut self) -> Result<(), CoreError> {
        let linked = project_links(&self.store.connection())?;
        let label = self.settings.label.trim().to_lowercase();
        for project in self.store.projects(false)? {
            let Some(label_id) = self
                .store
                .labels(project.id.clone())?
                .into_iter()
                .find(|l| l.name.to_lowercase() == label)
                .map(|l| l.id)
            else {
                continue;
            };
            let remote_of = self.remote_of()?;
            let waiting: Vec<TaskItem> = self
                .store
                .tasks(project.id.clone())?
                .into_iter()
                .filter(|t| t.label_ids.contains(&label_id) && !remote_of.contains_key(&t.id))
                .collect();
            if waiting.is_empty() {
                continue;
            }
            let Some(&remote_project) = linked.get(&project.id) else {
                self.report.unlinked.extend(
                    waiting.iter().map(|t| format!("{}-{} (link {} first)", project.key, t.number, project.key)),
                );
                continue;
            };
            let lanes = self.store.lanes(project.id.clone())?;
            // Parents first, so a child can point at its parent's new work package.
            let mut ordered = waiting;
            ordered.sort_by_key(|t| t.parent_id.is_some());
            for task in ordered {
                let remote_of = self.remote_of()?;
                let view = LocalView { catalog: &self.catalog, lanes: &lanes, remote_of: &remote_of };
                let fields = view.fields(&task, None, None);
                match self.remote.create(remote_project, &fields) {
                    Ok(wp) => {
                        save_link(&self.store.connection(), &task.id, &wp, &wp.fields)?;
                        record_sent(&self.store.connection(), &task.id, &format!("created as #{}", wp.id))?;
                        self.report.pushed_new += 1;
                    }
                    Err(error) => self.report.errors.push(format!("{}-{}: {error}", project.key, task.number)),
                }
            }
        }
        Ok(())
    }

    fn time(&mut self) -> Result<(), CoreError> {
        let remote_of = self.remote_of()?;
        if remote_of.is_empty() {
            return Ok(());
        }
        let entries = db::time_entries(&self.store.connection(), None)?;
        for entry in entries.iter().filter(|e| e.remote_id.is_none() && e.minutes.is_some()) {
            let (Some(&wp), Some(minutes)) = (remote_of.get(&entry.task_id), entry.minutes) else { continue };
            match self.remote.log_time(wp, &entry.spent_on, minutes, &entry.note) {
                Ok(id) => {
                    db::upsert_time_entry(
                        &self.store.connection(),
                        &TimeEntry { remote_id: Some(id), ..entry.clone() },
                    )?;
                    self.report.time_sent += 1;
                }
                Err(error) => self.report.errors.push(format!("time on #{wp}: {error}")),
            }
        }
        let known: HashSet<i64> =
            db::time_entries(&self.store.connection(), None)?.iter().filter_map(|e| e.remote_id).collect();
        let ids: Vec<i64> = remote_of.values().copied().collect();
        for time in self.remote.time_entries(&ids)?.into_iter().filter(|t| !known.contains(&t.id)) {
            let Some((task_id, _)) = remote_of.iter().find(|(_, wp)| **wp == time.work_package) else { continue };
            let conn = self.store.connection();
            db::upsert_time_entry(
                &conn,
                &TimeEntry {
                    id: db::new_id(),
                    task_id: task_id.clone(),
                    spent_on: time.spent_on.clone(),
                    started_at: db::now_millis(),
                    minutes: Some(time.minutes),
                    note: time.comment.clone(),
                    remote_id: Some(time.id),
                },
            )?;
            record(&conn, task_id, "time", "", &format!("{} (OpenProject)", format_minutes(time.minutes)))?;
            self.report.time_received += 1;
        }
        Ok(())
    }
}

// MARK: Formats the API uses

/// `PT1H30M`, `P1DT2H`, `PT45M`, `PT0.5H` → minutes. Days count 24 hours.
pub fn iso_minutes(text: &str) -> Option<i64> {
    let rest = text.strip_prefix('P')?;
    let (mut total, mut number, mut in_time) = (0.0, String::new(), false);
    for c in rest.chars() {
        match c {
            'T' => in_time = true,
            '0'..='9' | '.' => number.push(c),
            unit => {
                let value: f64 = number.parse().ok()?;
                number.clear();
                total += match (unit, in_time) {
                    ('D', false) => value * 1440.0,
                    ('W', false) => value * 10080.0,
                    ('H', true) => value * 60.0,
                    ('M', true) => value,
                    ('S', true) => value / 60.0,
                    _ => return None,
                };
            }
        }
    }
    number.is_empty().then(|| total.round() as i64)
}

pub fn iso_duration(minutes: i64) -> String {
    match (minutes / 60, minutes % 60) {
        (h, 0) => format!("PT{h}H"),
        (0, m) => format!("PT{m}M"),
        (h, m) => format!("PT{h}H{m}M"),
    }
}

/// `2026-12-06T18:00:00Z` or `…+03:00`, with or without fractions → Unix milliseconds.
pub fn iso_millis(text: &str) -> Option<i64> {
    let (date, time) = text.split_once('T')?;
    let mut d = date.split('-').map(|p| p.parse::<i64>());
    let (y, m, day) = (d.next()?.ok()?, d.next()?.ok()?, d.next()?.ok()?);
    let (clock, offset) = match time.find(['Z', '+', '-']) {
        Some(at) => time.split_at(at),
        None => (time, "Z"),
    };
    let mut t = clock.split(':');
    let (hh, mm) = (t.next()?.parse::<i64>().ok()?, t.next()?.parse::<i64>().ok()?);
    let seconds: f64 = t.next().unwrap_or("0").parse().ok()?;
    let offset_minutes = match offset {
        "Z" | "" => 0,
        sign_and => {
            let sign = if sign_and.starts_with('-') { -1 } else { 1 };
            let (oh, om) = sign_and[1..].split_once(':').unwrap_or((&sign_and[1..3.min(sign_and.len())], "0"));
            sign * (oh.parse::<i64>().ok()? * 60 + om.parse::<i64>().ok()?)
        }
    };
    // Days from 1970-01-01 (Howard Hinnant's days_from_civil).
    let y = if m <= 2 { y - 1 } else { y };
    let era = y.div_euclid(400);
    let yoe = y - era * 400;
    let doy = (153 * (if m > 2 { m - 3 } else { m + 9 }) + 2) / 5 + day - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    let days = era * 146_097 + doe - 719_468;
    let minutes = days * 1440 + hh * 60 + mm - offset_minutes;
    Some(minutes * 60_000 + (seconds * 1000.0).round() as i64)
}

// MARK: Commands (`openboard op …`)

/// `op_status`, `op_link`, `op_unlink`; setup and sync need the network and live in the HTTP client.
pub fn status(store: &ProjectStore) -> Result<Value, CoreError> {
    let settings = Settings::load().ok();
    // Before taking the connection: the store locks it for each call, and the lock doesn't nest.
    let projects = store.projects(true)?;
    let conn = store.connection();
    let linked = project_links(&conn)?;
    let count: i64 = conn.query_row("SELECT count(*) FROM remote_task", [], |row| row.get(0))?;
    let last: Option<i64> = conn.query_row("SELECT max(synced_at) FROM remote_task", [], |row| row.get(0))?;
    Ok(json!({
        "url": settings.as_ref().map(|s| s.url.clone()),
        "label": settings.as_ref().map(|s| s.label.clone()),
        "settings": settings_path(),
        "projects": linked.iter().map(|(local, remote)| json!({
            "project": projects.iter().find(|p| &p.id == local).map(|p| p.key.clone()),
            "openproject": remote,
        })).collect::<Vec<_>>(),
        "linked_tasks": count,
        "last_sync": last,
    }))
}

impl ProjectStore {
    pub(crate) fn task(&self, id: String) -> Result<TaskItem, CoreError> {
        db::task(&self.connection(), &id)
    }
}

/// Every task linked to a work package: local task id → work package id. For the app's badges.
pub fn linked_tasks(store: &ProjectStore) -> Result<HashMap<String, i64>, CoreError> {
    Ok(links(&store.connection())?.into_iter().map(|l| (l.task_id, l.remote_id)).collect())
}

#[cfg(test)]
pub mod fake;

#[cfg(test)]
mod tests;
