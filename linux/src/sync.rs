//! OpenProject sync in the background, once `openboard op setup` has run. Its own connection on its
//! own thread: the window sees what it writes through `data_version`, like an agent's writes.
//! It syncs every two minutes, ten seconds after the store changes elsewhere, and on request.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use gtk4::glib;
use openboard_core::ProjectStore;
use openboard_core::openproject::{self, Report, Settings};
use openboard_core::openproject_http::Client;

const EVERY: Duration = Duration::from_secs(120);
const AFTER_CHANGE: Duration = Duration::from_secs(10);

#[derive(Default)]
pub struct Sync {
    /// One line for the sidebar: when it last synced, or what went wrong.
    pub note: Mutex<String>,
    /// Problems from the last run, for the tooltip.
    pub detail: Mutex<String>,
    /// Notifications for the window to send: title and body.
    events: Mutex<Vec<(String, String)>>,
    now: AtomicBool,
}

impl Sync {
    pub fn request(&self) {
        self.now.store(true, Ordering::Relaxed);
        *self.note.lock().unwrap_or_else(|p| p.into_inner()) = "Syncing…".into();
    }

    pub fn note(&self) -> String {
        self.note.lock().unwrap_or_else(|p| p.into_inner()).clone()
    }

    pub fn take_events(&self) -> Vec<(String, String)> {
        std::mem::take(&mut *self.events.lock().unwrap_or_else(|p| p.into_inner()))
    }

    pub fn detail(&self) -> String {
        self.detail.lock().unwrap_or_else(|p| p.into_inner()).clone()
    }
}

fn clock() -> String {
    glib::DateTime::now_local().and_then(|now| now.format("%H:%M")).map(|t| t.to_string()).unwrap_or_default()
}

/// What a run is worth a notification for: work that arrived, and problems not already told.
fn events(report: &Report, detail: &str, told: &mut String) -> Vec<(String, String)> {
    let mut events = Vec::new();
    if report.pulled_new > 0 {
        let what = if report.pulled_new == 1 {
            "1 new work item".to_string()
        } else {
            format!("{} new work items", report.pulled_new)
        };
        events.push((format!("OpenProject: {what}"), "Assigned to you.".to_string()));
    }
    if !detail.is_empty() && detail != told {
        let count = detail.lines().count();
        let first = detail.lines().next().unwrap_or_default().to_string();
        events.push((format!("OpenProject: {count} to look at"), first));
    }
    *told = detail.to_string();
    events
}

fn summary(report: &Report) -> (String, String) {
    let moved = report.pulled_new + report.pushed_new + report.updated_here + report.updated_there;
    let mut note = format!("Synced {}", clock());
    if moved > 0 {
        note.push_str(&format!(" · {moved} changed"));
    }
    let problems: Vec<String> = report
        .errors
        .iter()
        .chain(&report.workflow)
        .chain(&report.conflicts)
        .chain(&report.unlinked)
        .cloned()
        .collect();
    if !problems.is_empty() {
        note.push_str(&format!(" · {} to look at", problems.len()));
    }
    (note, problems.join("\n"))
}

/// Starts the thread. Until OpenProject is set up (Settings › API) it stays quiet and the note empty.
pub fn start(store_path: String) -> Option<Arc<Sync>> {
    let shared = Arc::new(Sync { now: AtomicBool::new(true), ..Sync::default() });
    let sync = shared.clone();
    std::thread::spawn(move || {
        let Ok(store) = ProjectStore::open(store_path) else { return };
        let (mut last, mut seen) = (None::<Instant>, store.data_version().ok());
        let mut told = String::new();
        loop {
            let version = store.data_version().ok();
            let changed = version != seen && last.is_some_and(|at| at.elapsed() >= AFTER_CHANGE);
            let due = last.is_none_or(|at| at.elapsed() >= EVERY);
            if sync.now.swap(false, Ordering::Relaxed) || due || changed {
                // Settings are read each time, so the API tab takes effect without a restart.
                let Ok(settings) = Settings::load() else {
                    sync.note.lock().unwrap_or_else(|p| p.into_inner()).clear();
                    last = Some(Instant::now());
                    std::thread::sleep(Duration::from_secs(1));
                    continue;
                };
                let result = Client::new(&settings).and_then(|client| openproject::sync(&store, &client, &settings));
                let (note, detail) = match result {
                    Ok(report) => {
                        let (note, detail) = summary(&report);
                        let new = events(&report, &detail, &mut told);
                        sync.events.lock().unwrap_or_else(|p| p.into_inner()).extend(new);
                        (note, detail)
                    }
                    Err(error) => (format!("Not synced {} · offline?", clock()), error.to_string()),
                };
                *sync.note.lock().unwrap_or_else(|p| p.into_inner()) = note;
                *sync.detail.lock().unwrap_or_else(|p| p.into_inner()) = detail;
                last = Some(Instant::now());
                // Its own writes don't move `data_version`; only the window's and agents' do.
                seen = store.data_version().ok();
            }
            std::thread::sleep(Duration::from_secs(1));
        }
    });
    Some(shared)
}

#[cfg(test)]
mod tests {
    use openboard_core::openproject::Report;

    #[test]
    fn tells_new_work_and_each_problem_once() {
        let mut told = String::new();
        let report = Report { pulled_new: 2, ..Report::default() };
        let first = super::events(&report, "PP-3: conflict", &mut told);
        assert_eq!(first.len(), 2);
        assert_eq!(first[0].0, "OpenProject: 2 new work items");
        assert!(super::events(&Report::default(), "PP-3: conflict", &mut told).is_empty());
        assert_eq!(super::events(&Report::default(), "", &mut told).len(), 0);
    }
}
