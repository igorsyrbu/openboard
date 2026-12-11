//! Desktop notifications: once a day, what is overdue or due today; a timer left running for hours;
//! and what OpenProject sync brought in or needs a look. Clicking one brings the window forward.

use gtk::prelude::*;
use gtk::{gio, glib};
use gtk4 as gtk;
use openboard_core::TaskStatus;

use crate::{A, ui};

pub fn send(app: &A, id: &str, title: &str, body: &str) {
    let note = gio::Notification::new(title);
    if !body.is_empty() {
        note.set_body(Some(body));
    }
    if let Some(application) = app.win.application() {
        application.send_notification(Some(id), &note);
    }
}

/// The first call each day sends one summary of open work items that are overdue or due today.
pub fn due_digest(app: &A) {
    let today = ui::today();
    if app.st.borrow().notified == today {
        return;
    }
    let (mut overdue, mut due_today, mut lines) = (0, 0, Vec::new());
    for project in app.store.projects(false).unwrap_or_default() {
        for task in app.store.tasks(project.id.clone()).unwrap_or_default() {
            let Some(due) = task.due_date.as_deref() else { continue };
            if task.status == TaskStatus::Done || task.archived_at.is_some() || due > today.as_str() {
                continue;
            }
            if due < today.as_str() {
                overdue += 1
            } else {
                due_today += 1
            }
            lines.push(format!("{}-{}  {}", project.key, task.number, task.title));
        }
    }
    app.st.borrow_mut().notified = today;
    app.save_settings();
    if let Some(title) = digest_title(due_today, overdue) {
        let more = lines.len().saturating_sub(4);
        lines.truncate(4);
        if more > 0 {
            lines.push(format!("and {more} more"));
        }
        send(app, "due", &title, &lines.join("\n"));
    }
}

/// A timer left running this long gets one reminder, in case it was forgotten.
const LONG_TIMER_HOURS: i64 = 4;

/// Reminds once per timer that has run for `LONG_TIMER_HOURS` or more. `told` holds the entry reminded about.
pub fn long_timer(app: &A, told: &std::cell::RefCell<String>) {
    let Ok(Some(entry)) = app.store.running_timer() else { return };
    let now = glib::DateTime::now_utc().map(|t| t.to_unix() * 1000).unwrap_or(0);
    let hours = (now - entry.started_at) / 3_600_000;
    if hours < LONG_TIMER_HOURS || *told.borrow() == entry.id {
        return;
    }
    told.replace(entry.id.clone());
    let task = app.store.projects(false).unwrap_or_default().into_iter().find_map(|p| {
        let task = app.store.tasks(p.id.clone()).ok()?.into_iter().find(|t| t.id == entry.task_id)?;
        Some(format!("{}-{}  {}", p.key, task.number, task.title))
    });
    send(app, "timer", &format!("Timer running for {hours} hours"), &task.unwrap_or_default());
}

fn digest_title(due_today: usize, overdue: usize) -> Option<String> {
    let items = |n: usize| if n == 1 { "1 work item".to_string() } else { format!("{n} work items") };
    match (due_today, overdue) {
        (0, 0) => None,
        (d, 0) => Some(format!("{} due today", items(d))),
        (0, o) => Some(format!("{} overdue", items(o))),
        (d, o) => Some(format!("{} due today, {o} overdue", items(d))),
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn digest_titles() {
        assert_eq!(super::digest_title(0, 0), None);
        assert_eq!(super::digest_title(1, 0).unwrap(), "1 work item due today");
        assert_eq!(super::digest_title(0, 3).unwrap(), "3 work items overdue");
        assert_eq!(super::digest_title(2, 1).unwrap(), "2 work items due today, 1 overdue");
    }
}
