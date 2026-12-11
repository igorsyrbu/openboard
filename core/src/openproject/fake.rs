//! An in-memory OpenProject for the sync tests.

use std::cell::RefCell;
use std::collections::HashMap;

use super::*;

#[derive(Default)]
pub struct State {
    pub packages: HashMap<i64, WorkPackage>,
    pub projects: Vec<RemoteProject>,
    pub times: Vec<RemoteTime>,
    /// Status → statuses it may move to. Missing means any.
    pub workflow: HashMap<i64, Vec<i64>>,
    /// Work packages not assigned to the token user.
    pub not_mine: Vec<i64>,
    pub clock: i64,
    pub next_id: i64,
    pub updates: Vec<(i64, Vec<String>)>,
}

pub struct Server {
    pub state: RefCell<State>,
    pub catalog: Catalog,
}

pub fn catalog() -> Catalog {
    let named = |id, name: &str, closed, default, position| Named { id, name: name.into(), closed, default, position };
    Catalog {
        me: 7,
        statuses: vec![
            named(1, "New", false, true, 1),
            named(7, "In progress", false, false, 2),
            named(13, "On hold", false, false, 3),
            named(12, "Closed", true, false, 4),
            named(14, "Rejected", true, false, 5),
        ],
        priorities: vec![
            named(7, "Low", false, false, 1),
            named(8, "Normal", false, true, 2),
            named(9, "High", false, false, 3),
            named(10, "Immediate", false, false, 4),
        ],
        types: vec![
            named(1, "Task", false, true, 1),
            named(4, "Feature", false, false, 2),
            named(7, "Bug", false, false, 3),
        ],
    }
}

impl Default for Server {
    fn default() -> Self {
        Self::new()
    }
}

impl Server {
    pub fn new() -> Self {
        let state = State {
            projects: vec![RemoteProject { id: 8, identifier: "website".into(), name: "Website".into() }],
            next_id: 300,
            clock: 1_000,
            ..State::default()
        };
        Server { state: RefCell::new(state), catalog: catalog() }
    }

    /// A work package as a person would make it in the web app, assigned to the token user.
    pub fn add(&self, subject: &str, fields: Fields) -> i64 {
        let mut state = self.state.borrow_mut();
        state.next_id += 1;
        state.clock += 1_000;
        let id = state.next_id;
        let wp = WorkPackage {
            id,
            lock_version: 0,
            project: 8,
            updated_at: state.clock,
            fields: Fields { subject: subject.into(), ..fields },
            assignee: None,
        };
        state.packages.insert(id, wp);
        id
    }

    /// An edit in the web app, `at` Unix milliseconds.
    pub fn edit(&self, id: i64, at: i64, change: impl FnOnce(&mut Fields)) {
        let mut state = self.state.borrow_mut();
        let wp = state.packages.get_mut(&id).unwrap();
        change(&mut wp.fields);
        wp.lock_version += 1;
        wp.updated_at = at;
    }

    pub fn get(&self, id: i64) -> WorkPackage {
        self.state.borrow().packages[&id].clone()
    }
}

pub fn new_fields() -> Fields {
    Fields { status: 1, priority: 8, kind: 1, ..Fields::default() }
}

impl Remote for Server {
    fn catalog(&self) -> Result<Catalog, CoreError> {
        Ok(self.catalog.clone())
    }

    fn assigned_open(&self) -> Result<Vec<WorkPackage>, CoreError> {
        let state = self.state.borrow();
        let closed: Vec<i64> = self.catalog.statuses.iter().filter(|s| s.closed).map(|s| s.id).collect();
        let mut open: Vec<WorkPackage> = state
            .packages
            .values()
            .filter(|wp| !closed.contains(&wp.fields.status) && !state.not_mine.contains(&wp.id))
            .cloned()
            .collect();
        open.sort_by_key(|wp| wp.id);
        Ok(open)
    }

    fn work_packages(&self, ids: &[i64]) -> Result<Vec<WorkPackage>, CoreError> {
        let state = self.state.borrow();
        Ok(ids.iter().filter_map(|id| state.packages.get(id).cloned()).collect())
    }

    fn project(&self, key: &str) -> Result<RemoteProject, CoreError> {
        let state = self.state.borrow();
        state
            .projects
            .iter()
            .find(|p| p.id.to_string() == key || p.identifier == key)
            .cloned()
            .ok_or_else(|| CoreError::invalid(format!("no project {key}")))
    }

    fn allowed_statuses(&self, wp: &WorkPackage) -> Result<Vec<i64>, CoreError> {
        let state = self.state.borrow();
        let mut allowed = state
            .workflow
            .get(&wp.fields.status)
            .cloned()
            .unwrap_or_else(|| self.catalog.statuses.iter().map(|s| s.id).collect());
        allowed.push(wp.fields.status);
        Ok(allowed)
    }

    fn update(&self, wp: &WorkPackage, fields: &Fields, changed: &[&str]) -> Result<WorkPackage, CoreError> {
        let mut state = self.state.borrow_mut();
        state.clock += 1_000;
        let clock = state.clock;
        let stored = state.packages.get_mut(&wp.id).ok_or_else(|| CoreError::not_found("wp"))?;
        if stored.lock_version != wp.lock_version {
            return Err(CoreError::invalid("409 stale lock version"));
        }
        for key in changed {
            stored.fields.set(key, fields.get(key));
        }
        stored.lock_version += 1;
        stored.updated_at = clock;
        let saved = stored.clone();
        state.updates.push((wp.id, changed.iter().map(|k| k.to_string()).collect()));
        Ok(saved)
    }

    fn create(&self, project: i64, fields: &Fields) -> Result<WorkPackage, CoreError> {
        let mut state = self.state.borrow_mut();
        state.next_id += 1;
        state.clock += 1_000;
        let wp = WorkPackage {
            id: state.next_id,
            lock_version: 0,
            project,
            updated_at: state.clock,
            fields: fields.clone(),
            assignee: None,
        };
        state.packages.insert(wp.id, wp.clone());
        Ok(wp)
    }

    fn time_entries(&self, ids: &[i64]) -> Result<Vec<RemoteTime>, CoreError> {
        Ok(self.state.borrow().times.iter().filter(|t| ids.contains(&t.work_package)).cloned().collect())
    }

    fn log_time(&self, work_package: i64, spent_on: &str, minutes: i64, comment: &str) -> Result<i64, CoreError> {
        let mut state = self.state.borrow_mut();
        let id = 900 + state.times.len() as i64;
        state.times.push(RemoteTime { id, work_package, spent_on: spent_on.into(), minutes, comment: comment.into() });
        Ok(id)
    }
}
