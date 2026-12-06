//! Everything that opens over the window: prompts, the work item and project forms, Settings,
//! the Ctrl K bar, export, and import.

use std::cell::RefCell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use openboard_core::{ImportMode, NewProject, Project, TaskItem, TaskStatus, ThemeMode};

use crate::ui::{self, Glyph, Item, Rgb};
use crate::{A, View};

/// What a row of the Ctrl K bar does.
type Run = Rc<dyn Fn()>;
/// A command of the Ctrl K bar: title, shortcut, action.
type Command = (&'static str, &'static str, fn(&A));

/// A modal window on the page colors; Escape closes it.
fn modal(app: &A, title: &str, width: i32) -> (gtk::Window, gtk::Box) {
    let window = gtk::Window::builder()
        .transient_for(&app.win)
        .modal(true)
        .title(title)
        .default_width(width)
        .resizable(false)
        .build();
    window.add_css_class("ob-dialog-ob");
    let body = ui::vbox(10);
    body.set_margin_top(16);
    body.set_margin_bottom(16);
    body.set_margin_start(16);
    body.set_margin_end(16);
    window.set_child(Some(&body));
    let keys = gtk::EventControllerKey::new();
    let weak = window.downgrade();
    keys.connect_key_pressed(move |_, key, _, _| {
        if key == gdk::Key::Escape
            && let Some(window) = weak.upgrade()
        {
            window.close();
            return glib::Propagation::Stop;
        }
        glib::Propagation::Proceed
    });
    window.add_controller(keys);
    (window, body)
}

fn field(title: &str, value: &impl IsA<gtk::Widget>) -> gtk::Box {
    let row = ui::hbox(10);
    let label = ui::lbl(title, "dim");
    label.set_width_chars(10);
    row.append(&label);
    value.set_hexpand(true);
    row.append(value);
    row
}

/// Cancel and the main button, right-aligned.
fn buttons(window: &gtk::Window, action: &str, f: impl Fn() + 'static) -> gtk::Box {
    let row = ui::hbox(8);
    row.set_margin_top(6);
    row.append(&ui::spacer());
    let weak = window.downgrade();
    row.append(&ui::text_button("Cancel", "pill", move || {
        if let Some(window) = weak.upgrade() {
            window.close();
        }
    }));
    row.append(&ui::text_button(action, "pill primary", f));
    row
}

pub fn confirm(app: &A, message: &str, detail: &str, action: &str, f: impl Fn() + 'static) {
    let dialog = gtk::AlertDialog::builder()
        .message(message)
        .detail(detail)
        .buttons(["Cancel", action])
        .cancel_button(0)
        .default_button(0)
        .modal(true)
        .build();
    dialog.choose(Some(&app.win), gio::Cancellable::NONE, move |choice| {
        if choice == Ok(1) {
            f();
        }
    });
}

/// Asks for one line of text; empty answers are dropped.
pub fn prompt(app: &A, title: &str, initial: &str, f: impl Fn(String) + 'static) {
    let (window, body) = modal(app, title, 360);
    let entry = gtk::Entry::new();
    entry.set_text(initial);
    body.append(&entry);
    let (weak, field) = (window.downgrade(), entry.clone());
    let submit = Rc::new(move || {
        let text = field.text().trim().to_string();
        if let Some(window) = weak.upgrade() {
            window.close();
        }
        if !text.is_empty() {
            f(text);
        }
    });
    let on_enter = submit.clone();
    entry.connect_activate(move |_| on_enter());
    body.append(&buttons(&window, "OK", move || submit()));
    window.present();
}

/// The New work item form. `lane` picks the lane; without one it is the first To Do lane.
pub fn new_task(app: &A, lane: Option<String>) {
    let (lanes, modules) = {
        let s = app.st.borrow();
        (s.lanes.clone(), s.modules.clone())
    };
    if lanes.is_empty() {
        app.error("Create a project first.");
        return;
    }
    let (window, body) = modal(app, "New work item", 520);
    let title = gtk::Entry::new();
    title.set_placeholder_text(Some("Title"));
    body.append(&title);
    let notes = gtk::TextView::new();
    crate::markdown::attach(&notes);
    notes.set_wrap_mode(gtk::WrapMode::WordChar);
    notes.add_css_class("ob-notes");
    notes.set_size_request(-1, 110);
    body.append(&notes);

    let lane_at = lane
        .and_then(|id| lanes.iter().position(|l| l.id == id))
        .or_else(|| lanes.iter().position(|l| l.status == TaskStatus::Todo))
        .unwrap_or(0);
    let lane_names: Vec<&str> = lanes.iter().map(|l| l.name.as_str()).collect();
    let lane_menu = gtk::DropDown::from_strings(&lane_names);
    lane_menu.set_selected(lane_at as u32);
    body.append(&field("Status", &lane_menu));
    let kinds: Vec<&str> = ui::KINDS.iter().map(|k| ui::kind_title(*k)).collect();
    let kind_menu = gtk::DropDown::from_strings(&kinds);
    body.append(&field("Type", &kind_menu));
    let prios: Vec<&str> = ui::PRIOS.iter().map(|p| ui::prio_title(*p)).collect();
    let prio_menu = gtk::DropDown::from_strings(&prios);
    prio_menu.set_selected(ui::PRIOS.len() as u32 - 1);
    body.append(&field("Priority", &prio_menu));
    let mut module_names = vec!["None"];
    module_names.extend(modules.iter().map(|m| m.name.as_str()));
    let module_menu = gtk::DropDown::from_strings(&module_names);
    body.append(&field("Module", &module_menu));
    let due = gtk::Entry::new();
    due.set_placeholder_text(Some("YYYY-MM-DD"));
    body.append(&field("Due date", &due));

    let (a, weak, title_field) = (app.clone(), window.downgrade(), title.clone());
    let create = Rc::new(move || {
        let lane = &lanes[(lane_menu.selected() as usize).min(lanes.len() - 1)];
        let Some(created) = a.act(a.store.create_task(lane.id.clone(), title_field.text().to_string(), false)) else {
            return;
        };
        let buffer = notes.buffer();
        let due = due.text().trim().to_string();
        let edited = TaskItem {
            notes: buffer.text(&buffer.start_iter(), &buffer.end_iter(), true).to_string(),
            kind: ui::KINDS[(kind_menu.selected() as usize).min(3)],
            priority: ui::PRIOS[(prio_menu.selected() as usize).min(4)],
            module_id: (module_menu.selected() as usize)
                .checked_sub(1)
                .and_then(|i| modules.get(i))
                .map(|m| m.id.clone()),
            due_date: (!due.is_empty()).then_some(due),
            ..created.clone()
        };
        // The item exists either way; a refused detail (a bad date) is shown and can be fixed in the panel.
        if edited != created {
            a.act(a.store.update_task(edited));
        }
        a.open_task(&created);
        if let Some(window) = weak.upgrade() {
            window.close();
        }
    });
    let on_enter = create.clone();
    title.connect_activate(move |_| on_enter());
    body.append(&buttons(&window, "Create", move || create()));
    window.present();
}

/// The project form: name, key, icon, and theme. `None` makes a new project.
pub fn edit_project(app: &A, project: Option<Project>) {
    let (window, body) = modal(app, if project.is_some() { "Edit project" } else { "New project" }, 440);
    let name = gtk::Entry::new();
    let key = gtk::Entry::new();
    key.set_placeholder_text(Some("From the name, like WEB"));
    key.set_max_length(5);
    body.append(&field("Name", &name));
    body.append(&field("Key", &key));

    // The icon is an emoji from the system picker; without one the tile shows the first letter.
    // `None` means untouched, so a symbol name set on a Mac is kept as it is.
    let icon: Rc<RefCell<Option<String>>> = Rc::default();
    let emoji = project.as_ref().map(|p| p.icon.as_str()).filter(|i| !i.is_ascii()).unwrap_or("None");
    let shown = gtk::Label::new(Some(emoji));
    let chooser = gtk::EmojiChooser::new();
    let (label, picked) = (shown.clone(), icon.clone());
    chooser.connect_emoji_picked(move |_, emoji| {
        label.set_text(emoji);
        picked.replace(Some(emoji.to_string()));
    });
    let pick = gtk::MenuButton::new();
    pick.set_child(Some(&shown));
    pick.set_popover(Some(&chooser));
    let icon_row = ui::hbox(8);
    icon_row.append(&pick);
    let (label, picked) = (shown.clone(), icon.clone());
    icon_row.append(&ui::text_button("Clear", "pill", move || {
        label.set_text("None");
        picked.replace(Some(String::new()));
    }));
    body.append(&field("Icon", &icon_row));

    // Up to three theme colors; the second and third count only when ticked.
    let existing = project.as_ref().map(ui::theme_colors).unwrap_or_else(|| vec![Rgb::token("indigo")]);
    let colors = ui::hbox(8);
    let mut pickers = Vec::new();
    for slot in 0..3 {
        let picker = gtk::ColorDialogButton::new(Some(gtk::ColorDialog::builder().with_alpha(false).build()));
        picker.set_rgba(&existing.get(slot).copied().unwrap_or(existing[0]).rgba());
        let used = gtk::CheckButton::new();
        used.set_active(slot < existing.len());
        used.set_visible(slot > 0);
        colors.append(&used);
        colors.append(&picker);
        pickers.push((used, picker));
    }
    body.append(&field("Colors", &colors));
    let mode = gtk::DropDown::from_strings(&["System", "Light", "Dark"]);
    body.append(&field("Sidebar", &mode));
    let intensity = gtk::Scale::with_range(gtk::Orientation::Horizontal, 0.0, 100.0, 1.0);
    intensity.set_value(50.0);
    body.append(&field("Intensity", &intensity));
    let grain = gtk::Scale::with_range(gtk::Orientation::Horizontal, 0.0, 100.0, 1.0);
    grain.set_value(project.as_ref().map(|p| p.theme_grain as f64).unwrap_or(0.0));
    body.append(&field("Grain", &grain));

    if let Some(p) = &project {
        name.set_text(&p.name);
        key.set_text(&p.key);
        mode.set_selected(match p.theme_mode {
            ThemeMode::Auto => 0,
            ThemeMode::Light => 1,
            ThemeMode::Dark => 2,
        });
        intensity.set_value(p.theme_intensity as f64);
    }

    let (a, weak, name_field) = (app.clone(), window.downgrade(), name.clone());
    let save = Rc::new(move || {
        let theme_colors: Vec<String> = pickers
            .iter()
            .filter(|(used, _)| used.is_active())
            .map(|(_, picker)| {
                let c = picker.rgba();
                Rgb(c.red() as f64, c.green() as f64, c.blue() as f64).css()
            })
            .collect();
        let theme_mode = [ThemeMode::Auto, ThemeMode::Light, ThemeMode::Dark][(mode.selected() as usize).min(2)];
        let (name, key) = (name_field.text().to_string(), key.text().to_string());
        let theme_intensity = intensity.value() as i64;
        let theme_grain = grain.value() as i64;
        let icon = icon.borrow().clone().or(project.as_ref().map(|p| p.icon.clone())).unwrap_or_default();
        let saved = match &project {
            Some(p) => a.store.update_project(Project {
                name,
                key,
                icon,
                theme_colors,
                theme_mode,
                theme_intensity,
                theme_grain,
                ..p.clone()
            }),
            None => a.store.create_project_from(NewProject {
                name,
                key,
                icon,
                color: String::new(),
                theme_colors,
                theme_mode,
                theme_intensity,
                theme_grain,
            }),
        };
        if let Some(saved) = a.act(saved) {
            a.open_project(&saved.id);
            if let Some(window) = weak.upgrade() {
                window.close();
            }
        }
    });
    let on_enter = save.clone();
    name.connect_activate(move |_| on_enter());
    body.append(&buttons(&window, "Save", move || save()));
    window.present();
}

/// The one project menu, for the page header and a right-click on a project in the bottom bar.
pub fn project_items(app: &A, project: &Project) -> Vec<Item> {
    let mut items = Vec::new();
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Edit project…", move || edit_project(&a, Some(p.clone()))));
    let (at, count) = {
        let s = app.st.borrow();
        (s.projects.iter().position(|p| p.id == project.id).unwrap_or(0), s.projects.len())
    };
    for (title, to) in [("Move left", at.wrapping_sub(1)), ("Move right", at + 1)] {
        if to < count {
            let (a, pid) = (app.clone(), project.id.clone());
            items.push(ui::item(title, move || {
                a.act(a.store.move_project(pid.clone(), to as u32));
            }));
        }
    }
    let (a, pid) = (app.clone(), project.id.clone());
    items.push(ui::item("Archived work items", move || {
        a.open_project(&pid);
        a.go(View::Archived);
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Export project…", move || export(&a, Some(p.clone()))));
    let (a, pid) = (app.clone(), project.id.clone());
    items.push(ui::item("Archive project", move || {
        a.act(a.store.set_project_archived(pid.clone(), true));
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Delete project…", move || {
        let (b, pid) = (a.clone(), p.id.clone());
        confirm(
            &a,
            &format!("Delete “{}”?", p.name),
            "The project and all of its work items are deleted. This can't be undone.",
            "Delete",
            move || {
                b.act(b.store.delete_project(pid.clone()));
            },
        );
    }));
    items
}

pub fn settings(app: &A) {
    let (window, body) = modal(app, "Settings", 440);
    let (appearance, accent) = {
        let s = app.st.borrow();
        (s.appearance, s.accent.clone())
    };
    let look = gtk::DropDown::from_strings(&["System", "Light", "Dark"]);
    look.set_selected(appearance.min(2) as u32);
    let a = app.clone();
    look.connect_selected_notify(move |look| {
        a.st.borrow_mut().appearance = look.selected() as u8;
        a.save_settings();
        a.refresh();
    });
    body.append(&field("Appearance", &look));

    let accents = gtk::DropDown::from_strings(&ui::TOKENS);
    accents.set_selected(ui::TOKENS.iter().position(|t| *t == accent).unwrap_or(1) as u32);
    let a = app.clone();
    accents.connect_selected_notify(move |accents| {
        a.st.borrow_mut().accent = ui::TOKENS[(accents.selected() as usize).min(ui::TOKENS.len() - 1)].into();
        a.save_settings();
        a.refresh();
    });
    body.append(&field("Accent", &accents));

    // The app icons `install.sh` put beside the data: choosing one copies it over the installed icon.
    let folder = glib::user_data_dir().join("OpenBoard/icons");
    let mut icons: Vec<String> = std::fs::read_dir(&folder)
        .map(|entries| entries.flatten().filter_map(|e| e.file_name().into_string().ok()).collect())
        .unwrap_or_default();
    icons.retain(|name| name.ends_with(".png"));
    icons.sort();
    if !icons.is_empty() {
        let names: Vec<&str> = icons.iter().map(|name| name.trim_end_matches(".png")).collect();
        let current = app.st.borrow().icon.clone();
        let wanted = if current.is_empty() { "columns-dark" } else { &current };
        let choice = gtk::DropDown::from_strings(&names);
        choice.set_selected(names.iter().position(|name| *name == wanted).unwrap_or(0) as u32);
        choice.set_tooltip_text(Some("Launchers may show the new icon only after you log in again."));
        let (a, icons) = (app.clone(), icons.clone());
        choice.connect_selected_notify(move |choice| {
            let Some(name) = icons.get(choice.selected() as usize) else { return };
            let target = glib::user_data_dir().join("icons/hicolor/256x256/apps/io.github.igorsyrbu.OpenBoard.png");
            match std::fs::copy(folder.join(name), &target) {
                Ok(_) => {
                    a.st.borrow_mut().icon = name.trim_end_matches(".png").into();
                    a.save_settings();
                }
                Err(error) => a.error(&format!("Couldn't write {}: {error}", target.display())),
            }
        });
        body.append(&field("App icon", &choice));
    }

    let data = ui::hbox(8);
    let a = app.clone();
    data.append(&ui::text_button("Export everything…", "pill", move || export(&a, None)));
    let a = app.clone();
    data.append(&ui::text_button("Import…", "pill", move || import(&a)));
    body.append(&field("Data", &data));
    let path = ui::wrapped(&app.store_path, "dim small", 48);
    path.set_selectable(true);
    body.append(&path);
    body.append(&ui::lbl("A JSON backup is written to Backups beside it once a day.", "dim small"));

    let archived: Vec<Project> =
        app.store.projects(true).unwrap_or_default().into_iter().filter(|p| p.archived).collect();
    if !archived.is_empty() {
        body.append(&ui::lbl("Archived projects", "strong"));
    }
    for project in archived {
        let row = ui::hbox(8);
        let name = ui::lbl(&project.name, "");
        name.set_hexpand(true);
        row.append(&name);
        let (a, target) = (app.clone(), row.clone());
        row.append(&ui::text_button("Restore", "pill", move || {
            if a.act(a.store.set_project_archived(project.id.clone(), false)).is_some() {
                target.set_visible(false);
            }
        }));
        body.append(&row);
    }
    window.present();
}

pub fn export(app: &A, project: Option<Project>) {
    let name = project.as_ref().map(|p| format!("OpenBoard {}.json", p.key)).unwrap_or("OpenBoard.json".into());
    let dialog = gtk::FileDialog::builder().title("Export").initial_name(name).build();
    let a = app.clone();
    dialog.save(Some(&app.win), gio::Cancellable::NONE, move |file| {
        let Some(path) = file.ok().and_then(|f| f.path()) else { return };
        let json = match &project {
            Some(p) => a.store.export_project_json(p.id.clone()),
            None => a.store.export_json(),
        };
        match json {
            Ok(json) => {
                if let Err(error) = std::fs::write(&path, json) {
                    a.error(&format!("Couldn't write {}: {error}", path.display()));
                }
            }
            Err(error) => a.error(&error.to_string()),
        }
    });
}

pub fn import(app: &A) {
    let dialog = gtk::FileDialog::builder().title("Import").build();
    let a = app.clone();
    dialog.open(Some(&app.win), gio::Cancellable::NONE, move |file| {
        let Some(path) = file.ok().and_then(|f| f.path()) else { return };
        let json = match std::fs::read_to_string(&path) {
            Ok(json) => json,
            Err(error) => return a.error(&format!("Couldn't read {}: {error}", path.display())),
        };
        let ask = gtk::AlertDialog::builder()
            .message("Import this file?")
            .detail(
                "Merge adds its items and overwrites items with the same id. Replace deletes everything here first.",
            )
            .buttons(["Cancel", "Merge", "Replace everything"])
            .cancel_button(0)
            .default_button(1)
            .modal(true)
            .build();
        let b = a.clone();
        ask.choose(Some(&a.win), gio::Cancellable::NONE, move |choice| {
            let mode = match choice {
                Ok(1) => ImportMode::Merge,
                Ok(2) => ImportMode::Replace,
                _ => return,
            };
            // Replace can't be undone from the app: keep what was here first, or don't replace.
            if mode == ImportMode::Replace && !b.write_backup("before import") {
                return b.error("Couldn't write a backup first, so nothing was replaced.");
            }
            if let Some(summary) = b.act(b.store.import_json(json.clone(), mode)) {
                b.error(&format!("Imported {} projects and {} work items.", summary.projects, summary.tasks));
            }
        });
    });
}

/// The Ctrl K bar: searches every project, and runs commands.
pub fn palette(app: &A) {
    let window = gtk::Window::builder().transient_for(&app.win).modal(true).decorated(false).default_width(560).build();
    window.add_css_class("ob-dialog-ob");
    let body = ui::vbox(6);
    body.set_margin_top(10);
    body.set_margin_bottom(10);
    body.set_margin_start(10);
    body.set_margin_end(10);
    let entry = gtk::Entry::new();
    entry.set_placeholder_text(Some("Search work items, projects, and commands"));
    let list = gtk::ListBox::new();
    list.set_selection_mode(gtk::SelectionMode::Browse);
    body.append(&entry);
    body.append(&list);
    window.set_child(Some(&body));

    let actions: Rc<RefCell<Vec<Run>>> = Rc::default();
    let fill = {
        let (a, list, actions) = (app.clone(), list.clone(), actions.clone());
        move |query: &str| {
            list.remove_all();
            let mut rows: Vec<(gtk::Widget, String, String, Run)> = Vec::new();
            let query = query.trim();
            if !query.is_empty() {
                let found = a.store.search(query.to_string(), 12).unwrap_or_default();
                let projects = a.st.borrow().projects.clone();
                for project in found.projects {
                    let (b, pid) = (a.clone(), project.id.clone());
                    rows.push((
                        ui::project_tile(&project, 16).upcast(),
                        project.name.clone(),
                        "Project".into(),
                        Rc::new(move || b.open_project(&pid)),
                    ));
                }
                for task in found.tasks {
                    let key = projects.iter().find(|p| p.id == task.project_id).map(|p| p.key.as_str()).unwrap_or("");
                    let b = a.clone();
                    rows.push((
                        ui::glyph(Glyph::Kind(task.kind), 16).upcast(),
                        task.title.clone(),
                        format!("{key}-{}", task.number),
                        Rc::new(move || b.open_task(&task)),
                    ));
                }
                for module in found.modules {
                    let b = a.clone();
                    rows.push((
                        ui::icon("cube").upcast(),
                        module.name.clone(),
                        "Module".into(),
                        Rc::new(move || {
                            b.open_project(&module.project_id);
                            b.show_items(crate::Filter::module(&module.id));
                        }),
                    ));
                }
            }
            let commands: [Command; 9] = [
                ("New work item", "Ctrl N", |a| new_task(a, None)),
                ("New project", "Ctrl Shift N", |a| edit_project(a, None)),
                ("Go to Home", "Ctrl 0", |a| a.go(View::Home)),
                ("Show as Kanban", "", |a| a.set_list(false)),
                ("Show as List", "", |a| a.set_list(true)),
                ("Hide or show the sidebar", "Ctrl S", |a| a.toggle_sidebar()),
                ("Settings", "Ctrl ,", settings),
                ("Export everything…", "Ctrl Shift E", |a| export(a, None)),
                ("Import…", "Ctrl Shift I", import),
            ];
            let wanted = query.to_lowercase();
            for (title, shortcut, run) in commands {
                if title.to_lowercase().contains(&wanted) {
                    let b = a.clone();
                    rows.push((ui::icon("chevron").upcast(), title.into(), shortcut.into(), Rc::new(move || run(&b))));
                }
            }
            let mut runs = Vec::new();
            for (icon, title, trailing, run) in rows {
                let row = ui::hbox(10);
                row.set_margin_top(5);
                row.set_margin_bottom(5);
                row.set_margin_start(6);
                row.set_margin_end(6);
                row.append(&icon);
                let label = ui::lbl(&title, "");
                label.set_hexpand(true);
                row.append(&label);
                row.append(&ui::lbl(&trailing, "dim small"));
                list.append(&row);
                runs.push(run);
            }
            actions.replace(runs);
            list.select_row(list.row_at_index(0).as_ref());
        }
    };
    fill("");
    let refill = fill.clone();
    entry.connect_changed(move |entry| refill(&entry.text()));

    let run = {
        let (weak, list, actions) = (window.downgrade(), list.clone(), actions.clone());
        Rc::new(move || {
            let index = list.selected_row().map(|row| row.index()).unwrap_or(0) as usize;
            let action = actions.borrow().get(index).cloned();
            if let Some(window) = weak.upgrade() {
                window.close();
            }
            if let Some(action) = action {
                action();
            }
        })
    };
    let on_enter = run.clone();
    entry.connect_activate(move |_| on_enter());
    let on_click = run.clone();
    list.connect_row_activated(move |_, _| on_click());

    // Up and Down move the selection while the caret stays in the field.
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (weak, rows) = (window.downgrade(), list.clone());
    keys.connect_key_pressed(move |_, key, _, _| {
        let step = match key {
            gdk::Key::Escape => {
                if let Some(window) = weak.upgrade() {
                    window.close();
                }
                return glib::Propagation::Stop;
            }
            gdk::Key::Down => 1,
            gdk::Key::Up => -1,
            _ => return glib::Propagation::Proceed,
        };
        let at = rows.selected_row().map(|row| row.index()).unwrap_or(0);
        if let Some(row) = rows.row_at_index(at + step) {
            rows.select_row(Some(&row));
        }
        glib::Propagation::Stop
    });
    window.add_controller(keys);
    window.present();
}
