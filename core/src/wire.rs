//! Compact binary wire encoder for high-throughput FFI snapshots (`WorkspaceSnapshot`,
//! `ProjectSnapshot`, `HomeSnapshot`, `AllPins`, and `SearchResults`).
//!
//! Uses a per-message string table (interning repeated project/lane/label/module UUIDs and tokens),
//! raw 16-byte UUID encoding, LEB128/ZigZag varints, wrapping delta timestamps, and bitmask-omitted
//! optional fields so snapshot wire payloads stay small and decode without JSON overhead.

use std::collections::HashMap;

use crate::error::CoreError;
use crate::model::{
    AgentSession, Lane, Module, Pin, PinKind, Priority, Project, TaskItem, TaskKind, TaskLabel, TaskStatus, ThemeMode,
};
use crate::store::{HomeSnapshot, ProjectSnapshot, WorkspaceSnapshot};

pub const WIRE_VERSION: u8 = 1;

struct StringTable {
    entries: Vec<String>,
    index: HashMap<String, u32>,
}

impl StringTable {
    fn new() -> Self {
        Self { entries: Vec::with_capacity(64), index: HashMap::with_capacity(64) }
    }

    fn intern(&mut self, value: &str) -> u32 {
        if let Some(&idx) = self.index.get(value) {
            return idx;
        }
        let idx = self.entries.len() as u32;
        self.entries.push(value.to_string());
        self.index.insert(value.to_string(), idx);
        idx
    }

    fn write_to(&self, out: &mut Vec<u8>) {
        write_uvarint(out, self.entries.len() as u64);
        for s in &self.entries {
            write_id(out, s);
        }
    }
}

fn write_uvarint(out: &mut Vec<u8>, mut value: u64) {
    while value >= 0x80 {
        out.push(((value as u8) & 0x7F) | 0x80);
        value >>= 7;
    }
    out.push(value as u8);
}

fn write_svarint(out: &mut Vec<u8>, value: i64) {
    let zigzag = ((value << 1) ^ (value >> 63)) as u64;
    write_uvarint(out, zigzag);
}

fn write_str(out: &mut Vec<u8>, value: &str) {
    write_uvarint(out, value.len() as u64);
    out.extend_from_slice(value.as_bytes());
}

/// Writes an identifier string. Standard lowercase hyphenated 8-4-4-4-12 UUIDs (36 ASCII bytes) are
/// packed into 1 tag byte + 16 raw bytes (saving 19 bytes per UUID); any other string falls back
/// to 0 tag byte + varint length + UTF-8 bytes so arbitrary IDs round-trip losslessly.
fn write_id(out: &mut Vec<u8>, value: &str) {
    let bytes = value.as_bytes();
    if bytes.len() == 36
        && bytes[8] == b'-'
        && bytes[13] == b'-'
        && bytes[18] == b'-'
        && bytes[23] == b'-'
        && bytes.iter().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f' | b'-'))
        && let Ok(uuid) = uuid::Uuid::try_parse(value)
    {
        out.push(1);
        out.extend_from_slice(uuid.as_bytes());
        return;
    }
    out.push(0);
    write_str(out, value);
}

fn write_opt_interned(out: &mut Vec<u8>, table: &mut StringTable, value: Option<&str>) {
    match value {
        None => write_uvarint(out, 0),
        Some(v) => write_uvarint(out, table.intern(v) as u64 + 1),
    }
}

fn finish_ok(table: StringTable, body: Vec<u8>) -> Vec<u8> {
    let mut out = Vec::with_capacity(2 + table.entries.len() * 20 + body.len());
    out.push(WIRE_VERSION);
    out.push(0); // status = ok
    table.write_to(&mut out);
    out.extend_from_slice(&body);
    out
}

pub fn encode_error(kind: u8, message: &str) -> Vec<u8> {
    let mut out = Vec::with_capacity(8 + message.len());
    out.push(WIRE_VERSION);
    out.push(1); // status = error
    out.push(kind);
    write_str(&mut out, message);
    out
}

pub fn encode_core_error(error: &CoreError) -> Vec<u8> {
    let kind = match error {
        CoreError::Storage { .. } => 0,
        CoreError::NotFound { .. } => 1,
        CoreError::InvalidInput { .. } => 2,
        CoreError::Import { .. } => 3,
    };
    encode_error(kind, &error.to_string())
}

fn write_projects(out: &mut Vec<u8>, table: &mut StringTable, projects: &[Project]) {
    write_uvarint(out, projects.len() as u64);
    let base_created = projects.first().map_or(0, |p| p.created_at);
    if !projects.is_empty() {
        write_svarint(out, base_created);
    }
    for p in projects {
        let mut flags: u8 = match p.theme_mode {
            ThemeMode::Auto => 0,
            ThemeMode::Light => 1,
            ThemeMode::Dark => 2,
        };
        if p.archived {
            flags |= 1 << 2;
        }
        if !p.notes.is_empty() {
            flags |= 1 << 3;
        }
        if !p.icon.is_empty() {
            flags |= 1 << 4;
        }
        if !p.theme_colors.is_empty() {
            flags |= 1 << 5;
        }
        if p.theme_intensity != 50 {
            flags |= 1 << 6;
        }
        if p.theme_grain != 0 {
            flags |= 1 << 7;
        }
        out.push(flags);
        write_uvarint(out, table.intern(&p.id) as u64);
        write_str(out, &p.name);
        write_str(out, &p.key);
        write_uvarint(out, table.intern(&p.color) as u64);
        write_svarint(out, p.sort_order);
        write_svarint(out, p.created_at.wrapping_sub(base_created));
        if !p.notes.is_empty() {
            write_str(out, &p.notes);
        }
        if !p.icon.is_empty() {
            write_str(out, &p.icon);
        }
        if !p.theme_colors.is_empty() {
            write_uvarint(out, p.theme_colors.len() as u64);
            for color in &p.theme_colors {
                write_str(out, color);
            }
        }
        if p.theme_intensity != 50 {
            write_svarint(out, p.theme_intensity);
        }
        if p.theme_grain != 0 {
            write_svarint(out, p.theme_grain);
        }
    }
}

fn write_pins(out: &mut Vec<u8>, table: &mut StringTable, pins: &[Pin]) {
    write_uvarint(out, pins.len() as u64);
    for pin in pins {
        let kind: u8 = match pin.kind {
            PinKind::Task => 0,
            PinKind::Cycle => 1,
            PinKind::Module => 2,
        };
        out.push(kind);
        write_id(out, &pin.id);
        write_uvarint(out, table.intern(&pin.project_id) as u64);
        write_id(out, &pin.item_id);
        write_svarint(out, pin.sort_order);
    }
}

fn write_lanes(out: &mut Vec<u8>, table: &mut StringTable, lanes: &[Lane]) {
    write_uvarint(out, lanes.len() as u64);
    for lane in lanes {
        let status: u8 = match lane.status {
            TaskStatus::Backlog => 0,
            TaskStatus::Todo => 1,
            TaskStatus::Doing => 2,
            TaskStatus::Done => 3,
        };
        out.push(status);
        write_uvarint(out, table.intern(&lane.id) as u64);
        write_uvarint(out, table.intern(&lane.project_id) as u64);
        write_str(out, &lane.name);
        write_svarint(out, lane.sort_order);
    }
}

fn write_labels(out: &mut Vec<u8>, table: &mut StringTable, labels: &[TaskLabel]) {
    write_uvarint(out, labels.len() as u64);
    for label in labels {
        write_uvarint(out, table.intern(&label.id) as u64);
        write_uvarint(out, table.intern(&label.project_id) as u64);
        write_str(out, &label.name);
        write_uvarint(out, table.intern(&label.color) as u64);
        write_svarint(out, label.sort_order);
    }
}

fn write_modules(out: &mut Vec<u8>, table: &mut StringTable, modules: &[Module]) {
    write_uvarint(out, modules.len() as u64);
    for module in modules {
        let mut flags = 0u8;
        if !module.description.is_empty() {
            flags |= 1;
        }
        if module.archived {
            flags |= 2;
        }
        out.push(flags);
        write_uvarint(out, table.intern(&module.id) as u64);
        write_uvarint(out, table.intern(&module.project_id) as u64);
        write_str(out, &module.name);
        if !module.description.is_empty() {
            write_str(out, &module.description);
        }
        write_svarint(out, module.sort_order);
    }
}

fn write_tasks(out: &mut Vec<u8>, table: &mut StringTable, tasks: &[TaskItem]) {
    write_uvarint(out, tasks.len() as u64);
    let base_created = tasks.first().map_or(0, |t| t.created_at);
    if !tasks.is_empty() {
        write_svarint(out, base_created);
    }
    for task in tasks {
        let status: u16 = match task.status {
            TaskStatus::Backlog => 0,
            TaskStatus::Todo => 1,
            TaskStatus::Doing => 2,
            TaskStatus::Done => 3,
        };
        let priority: u16 = match task.priority {
            Priority::NoPriority => 0,
            Priority::Low => 1,
            Priority::Medium => 2,
            Priority::High => 3,
            Priority::Urgent => 4,
        };
        let kind: u16 = match task.kind {
            TaskKind::Task => 0,
            TaskKind::Bug => 1,
            TaskKind::Feature => 2,
            TaskKind::Improvement => 3,
        };
        let session: u16 = match task.agent_session {
            AgentSession::None => 0,
            AgentSession::Working => 1,
            AgentSession::Blocked => 2,
            AgentSession::Idle => 3,
        };
        let has_extra = task.commit_id.is_some()
            || task.commit_date.is_some()
            || task.cycle_id.is_some()
            || task.archived_at.is_some()
            || task.parent_id.is_some();
        let mut flags: u16 = status | (priority << 2) | (kind << 5) | (session << 7);
        if !task.notes.is_empty() {
            flags |= 1 << 9;
        }
        if task.due_date.is_some() {
            flags |= 1 << 10;
        }
        if task.completed_at.is_some() {
            flags |= 1 << 11;
        }
        if task.module_id.is_some() {
            flags |= 1 << 12;
        }
        if !task.label_ids.is_empty() {
            flags |= 1 << 13;
        }
        if has_extra {
            flags |= 1 << 14;
        }
        if !task.agent.is_empty() {
            flags |= 1 << 15;
        }
        out.extend_from_slice(&flags.to_le_bytes());
        write_id(out, &task.id);
        write_uvarint(out, table.intern(&task.project_id) as u64);
        write_uvarint(out, table.intern(&task.lane_id) as u64);
        write_svarint(out, task.number);
        write_svarint(out, task.sort_order);
        write_svarint(out, task.created_at.wrapping_sub(base_created));
        write_str(out, &task.title);
        if !task.notes.is_empty() {
            write_str(out, &task.notes);
        }
        if let Some(due) = &task.due_date {
            write_str(out, due);
        }
        if let Some(completed) = task.completed_at {
            write_svarint(out, completed.wrapping_sub(base_created));
        }
        if let Some(module_id) = &task.module_id {
            write_uvarint(out, table.intern(module_id) as u64);
        }
        if !task.label_ids.is_empty() {
            write_uvarint(out, task.label_ids.len() as u64);
            for label_id in &task.label_ids {
                write_uvarint(out, table.intern(label_id) as u64);
            }
        }
        if has_extra {
            let mut extra = 0u8;
            if task.commit_id.is_some() {
                extra |= 1;
            }
            if task.commit_date.is_some() {
                extra |= 2;
            }
            if task.cycle_id.is_some() {
                extra |= 4;
            }
            if task.archived_at.is_some() {
                extra |= 8;
            }
            if task.parent_id.is_some() {
                extra |= 16;
            }
            out.push(extra);
            if let Some(cid) = &task.commit_id {
                write_str(out, cid);
            }
            if let Some(cdate) = &task.commit_date {
                write_str(out, cdate);
            }
            if let Some(cycle) = &task.cycle_id {
                write_uvarint(out, table.intern(cycle) as u64);
            }
            if let Some(archived) = task.archived_at {
                write_svarint(out, archived.wrapping_sub(base_created));
            }
            if let Some(parent_id) = &task.parent_id {
                write_uvarint(out, table.intern(parent_id) as u64);
            }
        }
        if !task.agent.is_empty() {
            write_uvarint(out, table.intern(&task.agent) as u64);
        }
    }
}

fn write_id_list(out: &mut Vec<u8>, ids: &[String]) {
    write_uvarint(out, ids.len() as u64);
    for id in ids {
        write_id(out, id);
    }
}

pub fn encode_workspace_snapshot(snap: &WorkspaceSnapshot) -> Vec<u8> {
    let mut table = StringTable::new();
    let mut body = Vec::with_capacity(2048);
    write_svarint(&mut body, snap.data_version);
    write_opt_interned(&mut body, &mut table, snap.active_project_id.as_deref());
    write_projects(&mut body, &mut table, &snap.projects);
    write_pins(&mut body, &mut table, &snap.pins);
    write_lanes(&mut body, &mut table, &snap.lanes);
    write_labels(&mut body, &mut table, &snap.labels);
    write_modules(&mut body, &mut table, &snap.modules);
    write_tasks(&mut body, &mut table, &snap.tasks);
    write_id_list(&mut body, &snap.blocked_task_ids);
    finish_ok(table, body)
}

pub fn encode_project_snapshot(snap: &ProjectSnapshot) -> Vec<u8> {
    let mut table = StringTable::new();
    let mut body = Vec::with_capacity(1024);
    write_svarint(&mut body, snap.data_version);
    write_lanes(&mut body, &mut table, &snap.lanes);
    write_labels(&mut body, &mut table, &snap.labels);
    write_modules(&mut body, &mut table, &snap.modules);
    write_tasks(&mut body, &mut table, &snap.tasks);
    write_id_list(&mut body, &snap.blocked_task_ids);
    finish_ok(table, body)
}

pub fn encode_home_snapshot(snap: &HomeSnapshot) -> Vec<u8> {
    let mut table = StringTable::new();
    let mut body = Vec::with_capacity(4096);
    write_svarint(&mut body, snap.data_version);
    write_tasks(&mut body, &mut table, &snap.tasks);
    write_id_list(&mut body, &snap.blocked_task_ids);
    finish_ok(table, body)
}

pub fn encode_pins(pins: &[Pin]) -> Vec<u8> {
    let mut table = StringTable::new();
    let mut body = Vec::with_capacity(256);
    write_pins(&mut body, &mut table, pins);
    finish_ok(table, body)
}

pub fn encode_search_results(results: &crate::search::SearchResults) -> Vec<u8> {
    let mut table = StringTable::new();
    let mut body = Vec::with_capacity(1024);
    write_projects(&mut body, &mut table, &results.projects);
    write_tasks(&mut body, &mut table, &results.tasks);
    write_modules(&mut body, &mut table, &results.modules);
    finish_ok(table, body)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn read_uvarint(buf: &[u8], pos: &mut usize) -> u64 {
        let mut result = 0u64;
        let mut shift = 0;
        loop {
            let b = buf[*pos];
            *pos += 1;
            result |= ((b & 0x7F) as u64) << shift;
            if (b & 0x80) == 0 {
                return result;
            }
            shift += 7;
        }
    }

    fn read_svarint(buf: &[u8], pos: &mut usize) -> i64 {
        let zz = read_uvarint(buf, pos);
        ((zz >> 1) as i64) ^ -((zz & 1) as i64)
    }

    #[test]
    fn uuid_packing_uses_17_bytes_and_preserves_non_canonical_strings() {
        let uuid = "550e8400-e29b-41d4-a716-446655440000";
        let mut packed = Vec::new();
        write_id(&mut packed, uuid);
        assert_eq!(packed.len(), 17);
        assert_eq!(packed[0], 1);

        // Uppercase or custom IDs fall back to raw UTF-8 so case/format is never altered.
        for custom in ["550E8400-E29B-41D4-A716-446655440000", "custom-id-123", "550e8400e29b41d4a7164466554400001234"]
        {
            let mut raw = Vec::new();
            write_id(&mut raw, custom);
            assert_eq!(raw[0], 0);
            let mut pos = 1;
            let len = read_uvarint(&raw, &mut pos) as usize;
            assert_eq!(&raw[pos..pos + len], custom.as_bytes());
        }
    }

    #[test]
    fn signed_varint_and_wrapping_deltas_cover_full_i64_range() {
        for value in [i64::MIN, -1000, -1, 0, 1, 63, 64, 1_000_000, i64::MAX] {
            let mut buf = Vec::new();
            write_svarint(&mut buf, value);
            let mut pos = 0;
            assert_eq!(read_svarint(&buf, &mut pos), value);
            assert_eq!(pos, buf.len());
        }

        let base = i64::MAX - 5;
        let other = i64::MIN + 10;
        let delta = other.wrapping_sub(base);
        assert_eq!(base.wrapping_add(delta), other);
    }

    #[test]
    fn encodes_errors_with_expected_wire_header_and_kind() {
        let buf = encode_core_error(&CoreError::not_found("WEB-9"));
        assert_eq!(buf[0], WIRE_VERSION);
        assert_eq!(buf[1], 1); // error
        assert_eq!(buf[2], 1); // NotFound
        let mut pos = 3;
        let len = read_uvarint(&buf, &mut pos) as usize;
        let msg = std::str::from_utf8(&buf[pos..pos + len]).unwrap();
        assert!(msg.contains("WEB-9"));
    }
}
