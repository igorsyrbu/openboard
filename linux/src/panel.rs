//! The selected work item beside the page: Details and History.

use gtk::prelude::*;
use gtk4 as gtk;
use openboard_core::{Lane, Module, TaskItem, TaskLabel, TimeEntry, format_minutes, parse_minutes};

use crate::A;
use crate::ui::{self, Glyph, Rgb};

/// Everything the panel shows except the two fields people type in.
#[derive(PartialEq)]
struct What {
    task: TaskItem,
    lanes: Vec<Lane>,
    labels: Vec<TaskLabel>,
    modules: Vec<Module>,
    key: String,
    history: bool,
    /// The other tasks of the project, for the parent menu and the sub-item list.
    others: Vec<(String, i64, String, Option<String>, String)>,
    time: Vec<TimeEntry>,
    /// The work package this task is synced with.
    remote: Option<i64>,
}

pub struct Key {
    what: What,
    title: gtk::Entry,
    notes: gtk::TextView,
}

fn notes_text(view: &gtk::TextView) -> String {
    let buffer = view.buffer();
    // Hidden characters too: the Markdown marks are in invisible tags and belong to the text.
    buffer.text(&buffer.start_iter(), &buffer.end_iter(), true).to_string()
}

fn prop(icon: &'static str, title: &str, value: &impl IsA<gtk::Widget>) -> gtk::Box {
    let row = ui::hbox(10);
    row.add_css_class("ob-sep");
    row.set_height_request(40);
    row.append(&ui::icon(icon));
    let label = ui::lbl(title, "");
    label.set_hexpand(true);
    row.append(&label);
    row.append(value);
    row
}

fn dropdown(options: &[&str], selected: usize, f: impl Fn(usize) + 'static) -> gtk::DropDown {
    let menu = gtk::DropDown::from_strings(options);
    menu.set_selected(selected as u32);
    menu.set_valign(gtk::Align::Center);
    menu.set_size_request(150, -1);
    menu.connect_selected_notify(move |menu| f(menu.selected() as usize));
    menu
}

pub fn build(app: &A) {
    let (what, title, notes) = {
        let s = app.st.borrow();
        let task = s.selected.as_ref().and_then(|id| s.tasks.iter().find(|t| &t.id == id));
        let Some(task) = task else {
            drop(s);
            // Removing a field that has focus saves it, which reads the state: nothing borrowed here.
            app.panel_key.replace(None);
            ui::clear(&app.panel);
            app.panel.set_visible(false);
            return;
        };
        let (title, notes) = (task.title.clone(), task.notes.clone());
        let what = What {
            task: TaskItem { title: String::new(), notes: String::new(), ..task.clone() },
            lanes: s.lanes.clone(),
            labels: s.labels.clone(),
            modules: s.modules.clone(),
            key: s.projects.iter().find(|p| p.id == s.pid).map(|p| p.key.clone()).unwrap_or_default(),
            history: s.history_tab,
            others: s
                .tasks
                .iter()
                .filter(|t| t.id != task.id)
                .map(|t| (t.id.clone(), t.number, t.title.clone(), t.parent_id.clone(), t.lane_id.clone()))
                .collect(),
            time: app.store.time_entries(task.id.clone()).unwrap_or_default(),
            remote: openboard_core::openproject::linked_tasks(&app.store).ok().and_then(|l| l.get(&task.id).copied()),
        };
        (what, title, notes)
    };

    // The same item with nothing else changed: keep the widgets, so typing and focus survive, and
    // only take in a title or notes that changed elsewhere (an agent) while the field is idle.
    if let Some(shown) = app.panel_key.borrow().as_ref()
        && shown.what == what
    {
        if !shown.title.has_focus() && shown.title.text() != title {
            shown.title.set_text(&title);
        }
        if !shown.notes.has_focus() && notes_text(&shown.notes) != notes {
            shown.notes.buffer().set_text(&notes);
        }
        return;
    }
    app.panel_key.replace(None);
    ui::clear(&app.panel);
    app.panel.set_visible(true);
    let task = TaskItem { title: title.clone(), notes: notes.clone(), ..what.task.clone() };
    let id = task.id.clone();

    let body = ui::vbox(10);
    body.set_size_request(360, -1);
    body.set_margin_top(12);
    body.set_margin_bottom(12);
    body.set_margin_start(8);
    body.set_margin_end(16);

    let tabs = ui::hbox(6);
    for (history, name) in [(false, "Details"), (true, "History")] {
        let a = app.clone();
        let class = if what.history == history { "pill on" } else { "pill" };
        let tab = ui::text_button(name, class, move || {
            a.st.borrow_mut().history_tab = history;
            a.refresh();
        });
        tab.set_hexpand(true);
        tabs.append(&tab);
    }
    let a = app.clone();
    tabs.append(&ui::button(&ui::icon("close"), "bare", "Close (Esc)", move || a.select(None)));
    body.append(&tabs);

    let crumb = ui::hbox(6);
    if let Some(project) = app.project() {
        crumb.append(&ui::project_tile(&project, 16));
        crumb.append(&ui::lbl(&project.name, "small strong"));
    }
    crumb.append(&ui::glyph(Glyph::Icon("chevron"), 10));
    crumb.append(&ui::lbl(&format!("{}-{}", what.key, task.number), "small strong"));
    if let Some(remote) = what.remote {
        let badge = ui::lbl(&format!("OpenProject #{remote}"), "dim small");
        badge.set_hexpand(true);
        badge.set_halign(gtk::Align::End);
        crumb.append(&badge);
    }
    body.append(&crumb);

    let title_field = gtk::Entry::new();
    title_field.set_text(&title);
    title_field.add_css_class("ob-plain");
    title_field.add_css_class("ob-title");
    let save_title = {
        let (a, id) = (app.clone(), id.clone());
        move |field: &gtk::Entry| {
            let text = field.text().trim().to_string();
            match a.task(&id) {
                // An empty title is refused by the core; put the saved one back instead of an alert.
                Some(saved) if text.is_empty() => field.set_text(&saved.title),
                Some(_) => a.edit_task(&id, |t| t.title = text),
                None => {}
            }
        }
    };
    let save = save_title.clone();
    title_field.connect_activate(move |field| save(field));
    let focus = gtk::EventControllerFocus::new();
    let field = title_field.clone();
    focus.connect_leave(move |_| save_title(&field));
    title_field.add_controller(focus);
    body.append(&title_field);

    let notes_view = gtk::TextView::new();
    notes_view.buffer().set_text(&notes);
    crate::markdown::attach(&notes_view);

    if what.history {
        let list = ui::vbox(10);
        for change in app.store.task_history(id.clone()).unwrap_or_default() {
            let entry = ui::vbox(2);
            let mut field = change.field.clone();
            if let Some(first) = field.get_mut(..1) {
                first.make_ascii_uppercase();
            }
            entry.append(&ui::lbl(&field, "strong"));
            let text = ui::change_text(&change);
            if !text.is_empty() {
                entry.append(&ui::wrapped(&text, "", 44));
            }
            entry.append(&ui::lbl(&format!("{} · {}", ui::stamp(change.at), ui::actor_text(&change)), "dim small"));
            list.append(&entry);
        }
        let scroller =
            gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).vexpand(true).child(&list).build();
        body.append(&scroller);
    } else {
        let lane_names: Vec<&str> = what.lanes.iter().map(|l| l.name.as_str()).collect();
        let lane_at = what.lanes.iter().position(|l| l.id == task.lane_id).unwrap_or(0);
        let (a, tid, lanes) = (app.clone(), id.clone(), what.lanes.clone());
        body.append(&prop(
            "half",
            "Status",
            &dropdown(&lane_names, lane_at, move |index| {
                let Some(lane) = lanes.get(index) else { return };
                let end = a.st.borrow().tasks.iter().filter(|t| t.lane_id == lane.id).count() as u32;
                a.act(a.store.move_task(tid.clone(), lane.id.clone(), end));
            }),
        ));

        let kinds: Vec<&str> = ui::KINDS.iter().map(|k| ui::kind_title(*k)).collect();
        let (a, tid) = (app.clone(), id.clone());
        let kind_at = ui::KINDS.iter().position(|k| *k == task.kind).unwrap_or(0);
        body.append(&prop(
            "grid",
            "Type",
            &dropdown(&kinds, kind_at, move |i| a.edit_task(&tid, |t| t.kind = ui::KINDS[i.min(3)])),
        ));

        let prios: Vec<&str> = ui::PRIOS.iter().map(|p| ui::prio_title(*p)).collect();
        let (a, tid) = (app.clone(), id.clone());
        let prio_at = ui::PRIOS.iter().position(|p| *p == task.priority).unwrap_or(0);
        body.append(&prop(
            "alert",
            "Priority",
            &dropdown(&prios, prio_at, move |i| a.edit_task(&tid, |t| t.priority = ui::PRIOS[i.min(4)])),
        ));

        // Labels: the ones set as chips, and a "+" that lists them all with checkboxes.
        let labels = ui::hbox(5);
        let mut shown = Vec::new();
        for label in what.labels.iter().filter(|l| task.label_ids.contains(&l.id)) {
            shown.push(ui::chip(Some(ui::glyph(Glyph::Dot(Rgb::token(&label.color)), 10)), &label.name, ""));
        }
        labels.append(&ui::flow(shown, 200));
        let choices = ui::vbox(4);
        if what.labels.is_empty() {
            choices.append(&ui::lbl("No labels yet. Add them on the Labels page.", "dim"));
        }
        let mut checks = Vec::new();
        for label in &what.labels {
            let check = gtk::CheckButton::with_label(&label.name);
            check.set_active(task.label_ids.contains(&label.id));
            choices.append(&check);
            checks.push((label.id.clone(), check));
        }
        let pop = gtk::Popover::new();
        pop.set_child(Some(&choices));
        // Saved when the list closes, so ticking several labels is one change and one redraw.
        let (a, tid) = (app.clone(), id.clone());
        pop.connect_closed(move |_| {
            let mut ids: Vec<String> =
                checks.iter().filter(|(_, check)| check.is_active()).map(|(id, _)| id.clone()).collect();
            ids.sort();
            let Some(mut saved) = a.task(&tid).map(|t| t.label_ids) else { return };
            saved.sort();
            if saved != ids {
                a.act(a.store.set_task_labels(tid.clone(), ids));
            }
        });
        let add = gtk::MenuButton::new();
        add.set_child(Some(&ui::icon("plus")));
        add.add_css_class("ob-bare");
        add.set_valign(gtk::Align::Center);
        add.set_popover(Some(&pop));
        labels.append(&add);
        body.append(&prop("tag", "Labels", &labels));

        let due = gtk::Entry::new();
        due.set_text(task.due_date.as_deref().unwrap_or(""));
        due.set_placeholder_text(Some("YYYY-MM-DD"));
        due.set_max_width_chars(11);
        due.set_width_chars(11);
        due.set_valign(gtk::Align::Center);
        let save_due = {
            let (a, tid) = (app.clone(), id.clone());
            move |field: &gtk::Entry| {
                let text = field.text().trim().to_string();
                a.edit_task(&tid, |t| t.due_date = (!text.is_empty()).then_some(text));
            }
        };
        let save = save_due.clone();
        due.connect_activate(move |field| save(field));
        let focus = gtk::EventControllerFocus::new();
        let field = due.clone();
        focus.connect_leave(move |_| save_due(&field));
        due.add_controller(focus);
        body.append(&prop("calendar", "Due date", &due));

        let mut module_names = vec!["None"];
        module_names.extend(what.modules.iter().map(|m| m.name.as_str()));
        let module_at =
            what.modules.iter().position(|m| Some(&m.id) == task.module_id.as_ref()).map(|i| i + 1).unwrap_or(0);
        let (a, tid, modules) = (app.clone(), id.clone(), what.modules.clone());
        body.append(&prop(
            "cube",
            "Module",
            &dropdown(&module_names, module_at, move |i| {
                let module = i.checked_sub(1).and_then(|i| modules.get(i)).map(|m| m.id.clone());
                a.edit_task(&tid, |t| t.module_id = module);
            }),
        ));

        parent_and_estimate(app, &what, &task, &body);
        sub_items(app, &what, &task, &body);
        time_section(app, &what, &task, &body);

        let notes_title = ui::hbox(8);
        notes_title.set_margin_top(8);
        let notes_label = ui::lbl("Notes", "strong small");
        notes_label.set_hexpand(true);
        notes_label.set_xalign(0.0);
        notes_title.append(&notes_label);
        // Links a Nextcloud file into the notes; the picker connects first if needed.
        {
            let (a, tid, view) = (app.clone(), id.clone(), notes_view.clone());
            notes_title.append(&ui::text_button("Add file", "pill", move || {
                let (b, tid, view) = (a.clone(), tid.clone(), view.clone());
                crate::dialogs::pick_file(&a, move |name, link| {
                    let mut text = notes_text(&view);
                    if !text.is_empty() && !text.ends_with('\n') {
                        text.push('\n');
                    }
                    text.push_str(&format!("[{}]({link})", name.replace(['[', ']'], "")));
                    view.buffer().set_text(&text);
                    b.edit_task(&tid, |t| t.notes = text);
                });
            }));
        }
        body.append(&notes_title);
        notes_view.set_wrap_mode(gtk::WrapMode::WordChar);
        notes_view.add_css_class("ob-plain");
        notes_view.add_css_class("ob-notes");
        let focus = gtk::EventControllerFocus::new();
        let (a, tid, view) = (app.clone(), id.clone(), notes_view.clone());
        focus.connect_leave(move |_| {
            let text = notes_text(&view);
            a.edit_task(&tid, |t| t.notes = text);
        });
        notes_view.add_controller(focus);
        let scroller = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .vexpand(true)
            .child(&notes_view)
            .build();
        body.append(&scroller);
        body.append(&ui::lbl(&format!("Created  {}", ui::stamp(task.created_at)), "dim small"));
    }

    app.panel.append(&body);
    app.panel_key.replace(Some(Key { what, title: title_field, notes: notes_view }));
}

/// An entry that saves on Return and on leaving it.
fn saving_entry(text: &str, placeholder: &str, chars: i32, save: impl Fn(&gtk::Entry) + Clone + 'static) -> gtk::Entry {
    let entry = gtk::Entry::new();
    entry.set_text(text);
    entry.set_placeholder_text(Some(placeholder));
    entry.set_width_chars(chars);
    entry.set_max_width_chars(chars);
    entry.set_valign(gtk::Align::Center);
    let on_enter = save.clone();
    entry.connect_activate(move |field| on_enter(field));
    let focus = gtk::EventControllerFocus::new();
    let field = entry.clone();
    focus.connect_leave(move |_| save(&field));
    entry.add_controller(focus);
    entry
}

fn section_title(text: &str, aside: &str) -> gtk::Box {
    let row = ui::hbox(6);
    row.set_margin_top(8);
    let title = ui::lbl(text, "strong small");
    title.set_hexpand(true);
    title.set_halign(gtk::Align::Start);
    row.append(&title);
    if !aside.is_empty() {
        row.append(&ui::lbl(aside, "dim small"));
    }
    row
}

/// Parent (any task of the project but this one and its own sub-items) and estimate.
fn parent_and_estimate(app: &A, what: &What, task: &TaskItem, body: &gtk::Box) {
    // This task's sub-items, at any depth, can't be its parent.
    let mut below = vec![task.id.clone()];
    let mut grew = true;
    while grew {
        grew = false;
        for (id, _, _, parent, _) in &what.others {
            if parent.as_ref().is_some_and(|p| below.contains(p)) && !below.contains(id) {
                below.push(id.clone());
                grew = true;
            }
        }
    }
    let choices: Vec<(String, String)> = what
        .others
        .iter()
        .filter(|(id, ..)| !below.contains(id))
        .map(|(id, number, title, ..)| (id.clone(), format!("{}-{number} {title}", what.key)))
        .collect();
    let mut names = vec!["None"];
    names.extend(choices.iter().map(|(_, name)| name.as_str()));
    let at = choices.iter().position(|(id, _)| Some(id) == task.parent_id.as_ref()).map_or(0, |i| i + 1);
    let ids: Vec<String> = choices.iter().map(|(id, _)| id.clone()).collect();
    let (a, tid) = (app.clone(), task.id.clone());
    let menu = dropdown(&names, at, move |i| {
        let parent = i.checked_sub(1).and_then(|i| ids.get(i)).cloned();
        a.edit_task(&tid, |t| t.parent_id = parent);
    });
    body.append(&prop("layers", "Parent", &menu));

    let (a, tid) = (app.clone(), task.id.clone());
    let estimate =
        saving_entry(&task.estimate_minutes.map(format_minutes).unwrap_or_default(), "2h", 8, move |field| {
            let text = field.text().trim().to_string();
            let minutes = if text.is_empty() { Ok(None) } else { parse_minutes(&text).map(Some) };
            match minutes {
                Ok(minutes) => a.edit_task(&tid, |t| t.estimate_minutes = minutes),
                Err(error) => {
                    let saved = a.task(&tid).and_then(|t| t.estimate_minutes).map(format_minutes).unwrap_or_default();
                    field.set_text(&saved);
                    a.error(&error.to_string());
                }
            }
        });
    body.append(&prop("clock", "Estimate", &estimate));
}

/// Sub-items: each opens on click; a field adds one in this task's lane.
fn sub_items(app: &A, what: &What, task: &TaskItem, body: &gtk::Box) {
    let children: Vec<_> = what.others.iter().filter(|(.., parent, _)| parent.as_ref() == Some(&task.id)).collect();
    let done = children
        .iter()
        .filter(|(.., lane)| what.lanes.iter().any(|l| &l.id == lane && l.status == openboard_core::TaskStatus::Done))
        .count();
    let aside = if children.is_empty() { String::new() } else { format!("{done} of {} done", children.len()) };
    body.append(&section_title("Sub-items", &aside));
    for (id, number, title, _, lane) in children {
        let row = ui::hbox(8);
        row.append(&ui::lbl(&format!("{}-{number}", what.key), "dim small"));
        let name = ui::lbl(title, "");
        name.set_hexpand(true);
        name.set_halign(gtk::Align::Start);
        name.set_ellipsize(gtk::pango::EllipsizeMode::End);
        row.append(&name);
        let lane_name = what.lanes.iter().find(|l| &l.id == lane).map(|l| l.name.as_str()).unwrap_or("");
        row.append(&ui::lbl(lane_name, "dim small"));
        let (a, id) = (app.clone(), id.clone());
        body.append(&ui::button(&row, "bare", "Open", move || a.select(Some(id.clone()))));
    }
    let (a, parent, lane) = (app.clone(), task.id.clone(), task.lane_id.clone());
    let add = gtk::Entry::new();
    add.set_placeholder_text(Some("Add a sub-item, Return"));
    add.connect_activate(move |field| {
        let title = field.text().trim().to_string();
        if title.is_empty() {
            return;
        }
        let made = a
            .store
            .create_task(lane.clone(), title, false)
            .and_then(|child| a.store.update_task(TaskItem { parent_id: Some(parent.clone()), ..child }));
        if a.act(made).is_some() {
            field.set_text("");
        }
    });
    body.append(&add);
}

/// Time: a start/stop timer, quick logging, the total against the estimate, recent entries.
fn time_section(app: &A, what: &What, task: &TaskItem, body: &gtk::Box) {
    let total: i64 = what.time.iter().filter_map(|e| e.minutes).sum();
    let aside = match task.estimate_minutes {
        Some(estimate) => format!("{} of {}", format_minutes(total), format_minutes(estimate)),
        None if total > 0 => format_minutes(total),
        None => String::new(),
    };
    body.append(&section_title("Time", &aside));

    let row = ui::hbox(8);
    let running = what.time.iter().find(|e| e.minutes.is_none());
    let a = app.clone();
    let tid = task.id.clone();
    let timer = match running {
        Some(entry) => {
            let since = gtk::glib::DateTime::from_unix_local(entry.started_at / 1000)
                .and_then(|d| d.format("%H:%M"))
                .map(|t| t.to_string())
                .unwrap_or_default();
            row.append(&ui::lbl(&format!("Running since {since}"), "small"));
            ui::text_button("Stop", "pill on", move || {
                a.act(a.store.stop_timer());
            })
        }
        None => ui::text_button("Start timer", "pill", move || {
            a.act(a.store.start_timer(tid.clone()));
        }),
    };
    row.prepend(&timer);
    let spacer = ui::hbox(0);
    spacer.set_hexpand(true);
    row.append(&spacer);
    let (a, tid) = (app.clone(), task.id.clone());
    let log = gtk::Entry::new();
    log.set_placeholder_text(Some("Log 45m"));
    log.set_width_chars(8);
    log.set_max_width_chars(8);
    log.connect_activate(move |field| {
        let text = field.text().trim().to_string();
        match parse_minutes(&text) {
            Ok(minutes) => {
                if a.act(a.store.log_time(tid.clone(), minutes, String::new(), String::new())).is_some() {
                    field.set_text("");
                }
            }
            Err(error) => a.error(&error.to_string()),
        }
    });
    row.append(&log);
    body.append(&row);

    for entry in what.time.iter().filter(|e| e.minutes.is_some()).take(5) {
        let line = ui::hbox(8);
        line.append(&ui::lbl(&entry.spent_on, "dim small"));
        let text = ui::lbl(&format_minutes(entry.minutes.unwrap_or(0)), "small");
        line.append(&text);
        let note = ui::lbl(&entry.note, "dim small");
        note.set_hexpand(true);
        note.set_halign(gtk::Align::Start);
        note.set_ellipsize(gtk::pango::EllipsizeMode::End);
        line.append(&note);
        if entry.remote_id.is_some() {
            line.append(&ui::lbl("OpenProject", "dim small"));
        } else {
            // Only what hasn't gone to OpenProject yet: there it would stay and come back.
            let (a, id) = (app.clone(), entry.id.clone());
            line.append(&ui::button(&ui::icon("close"), "bare", "Remove", move || {
                a.act(a.store.delete_time_entry(id.clone()));
            }));
        }
        body.append(&line);
    }
}
