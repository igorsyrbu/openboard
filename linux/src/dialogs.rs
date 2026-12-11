//! Everything that opens over the window: prompts, the work item and project forms, Settings,
//! the Ctrl K bar, export, and import.

use std::cell::RefCell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use openboard_core::{ImportMode, NewProject, Project, TaskItem, TaskStatus, ThemeMode};

use crate::ui::{self, Glyph, Item, Rgb};
use crate::{A, View, pickers};

/// The accent colors of Settings, as in the Mac app.
const ACCENTS: [&str; 10] =
    ["system", "indigo", "blue", "purple", "pink", "red", "orange", "green", "teal", "graphite"];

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
    if let Some(day) = crate::pages::week_due(&app.st.borrow()) {
        due.set_text(&day);
    }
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

/// The icon picker for a stored project: every pick saves at once.
pub fn change_icon(app: &A, anchor: &impl IsA<gtk::Widget>, side: gtk::PositionType, project: &Project) {
    let (a, pid) = (app.clone(), project.id.clone());
    pickers::icon_picker(anchor, side, &project.icon, move |icon| {
        // The project as it is now: its name or theme may have changed while the picker was open.
        let stored = a.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
        if let Some(stored) = stored {
            a.act(a.store.update_project(Project { icon: icon.to_string(), ..stored }));
        }
    });
}

/// The theme editor beside the sidebar: the window shows every change, and closing it saves.
pub fn edit_theme(app: &A, project: &Project) {
    let (a, b, pid) = (app.clone(), app.clone(), project.id.clone());
    let anchor = if app.sidebar.is_visible() { &app.sidebar } else { &app.page };
    pickers::theme_editor(
        anchor,
        gtk::PositionType::Right,
        project.clone(),
        move |draft| {
            a.preview.replace(Some(draft.clone()));
            a.restyle();
        },
        move |draft| {
            b.preview.take();
            let stored = b.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
            match (draft, stored) {
                (Some(draft), Some(stored)) => {
                    b.act(b.store.update_project(Project {
                        theme_colors: draft.theme_colors.clone(),
                        theme_mode: draft.theme_mode,
                        theme_intensity: draft.theme_intensity,
                        theme_grain: draft.theme_grain,
                        ..stored
                    }));
                }
                _ => b.restyle(),
            }
        },
    );
}

/// The project form: name, key, icon, and theme. `None` makes a new project, which starts as the
/// Mac app's does: a folder icon, the next color in the rotation, and the theme at half strength.
pub fn edit_project(app: &A, project: Option<Project>) {
    let is_new = project.is_none();
    let (window, body) = modal(app, if is_new { "New project" } else { "Project settings" }, 440);
    let draft = Rc::new(RefCell::new(project.unwrap_or_else(|| Project {
        id: String::new(),
        name: String::new(),
        notes: String::new(),
        archived: false,
        sort_order: 0,
        created_at: 0,
        key: String::new(),
        icon: "folder".into(),
        color: ui::TOKENS[app.st.borrow().projects.len() % ui::TOKENS.len()].into(),
        theme_colors: Vec::new(),
        theme_mode: ThemeMode::Auto,
        theme_intensity: 50,
        theme_grain: 0,
    })));
    let name = gtk::Entry::new();
    name.set_text(&draft.borrow().name);
    let key = gtk::Entry::new();
    key.set_text(&draft.borrow().key);
    key.set_placeholder_text(Some("From the name, like WEB"));
    key.set_max_length(5);
    body.append(&field("Name", &name));
    body.append(&field("Key", &key));

    // Icon and theme open the same pickers as the page; here they change the draft until Save.
    let looks = ui::hbox(8);
    let icon = gtk::Button::new();
    icon.set_child(Some(&ui::project_icon(&draft.borrow().icon, 24)));
    icon.add_css_class("ob-pill");
    icon.set_tooltip_text(Some("Change Icon…"));
    let d = draft.clone();
    icon.connect_clicked(move |button| {
        let (d, shown) = (d.clone(), button.clone());
        let current = d.borrow().icon.clone();
        pickers::icon_picker(button, gtk::PositionType::Bottom, &current, move |picked| {
            d.borrow_mut().icon = picked.to_string();
            shown.set_child(Some(&ui::project_icon(picked, 24)));
        });
    });
    looks.append(&icon);
    let theme = gtk::Button::with_label("Edit Theme…");
    theme.add_css_class("ob-pill");
    let (a, d) = (app.clone(), draft.clone());
    theme.connect_clicked(move |button| {
        let (a, d) = (a.clone(), d.clone());
        let current = d.borrow().clone();
        pickers::theme_editor(
            button,
            gtk::PositionType::Right,
            current,
            move |edited| {
                {
                    let mut d = d.borrow_mut();
                    d.theme_colors = edited.theme_colors.clone();
                    (d.theme_mode, d.theme_intensity, d.theme_grain) =
                        (edited.theme_mode, edited.theme_intensity, edited.theme_grain);
                }
                a.preview.replace(Some(d.borrow().clone()));
                a.restyle();
            },
            |_| {},
        );
    });
    looks.append(&theme);
    looks.append(&ui::spacer());
    body.append(&field("Look", &looks));

    // The window shows the draft's theme while the form is open, saved or not.
    let a = app.clone();
    window.connect_close_request(move |_| {
        a.preview.take();
        a.restyle();
        glib::Propagation::Proceed
    });

    let (a, weak, name_field) = (app.clone(), window.downgrade(), name.clone());
    let save = Rc::new(move || {
        let draft =
            Project { name: name_field.text().to_string(), key: key.text().to_string(), ..draft.borrow().clone() };
        let saved = if is_new {
            a.store.create_project_from(NewProject {
                name: draft.name,
                key: draft.key,
                icon: draft.icon,
                color: draft.color,
                theme_colors: draft.theme_colors,
                theme_mode: draft.theme_mode,
                theme_intensity: draft.theme_intensity,
                theme_grain: draft.theme_grain,
            })
        } else {
            a.store.update_project(draft)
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
    body.append(&buttons(&window, if is_new { "Create" } else { "Save" }, move || save()));
    window.present();
}

/// The one project menu, for the page header and a right-click on a project in the bottom bar.
pub fn project_items(app: &A, project: &Project) -> Vec<Item> {
    let mut items = Vec::new();
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Change Icon…", move || {
        let anchor = if a.sidebar.is_visible() { &a.sidebar } else { &a.page };
        change_icon(&a, anchor, gtk::PositionType::Right, &p);
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Edit Theme…", move || edit_theme(&a, &p)));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Project Settings…", move || edit_project(&a, Some(p.clone()))));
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
    let (window, outer) = modal(app, "Settings", 480);
    // Three tabs: General, API (where OpenBoard syncs to), and Nextcloud (where files are linked from).
    let body = ui::vbox(10);
    let api = ui::vbox(10);
    api.set_visible(false);
    let cloud = ui::vbox(10);
    cloud.set_visible(false);
    let tabs = ui::hbox(6);
    let buttons: Rc<RefCell<Vec<gtk::Button>>> = Rc::default();
    for (index, name) in ["General", "API", "Nextcloud"].into_iter().enumerate() {
        let (general, api, cloud, all) = (body.clone(), api.clone(), cloud.clone(), buttons.clone());
        let tab = ui::text_button(name, if index == 0 { "pill on" } else { "pill" }, move || {
            general.set_visible(index == 0);
            api.set_visible(index == 1);
            cloud.set_visible(index == 2);
            for (i, b) in all.borrow().iter().enumerate() {
                if i == index { b.add_css_class("ob-on") } else { b.remove_css_class("ob-on") }
            }
        });
        tab.set_hexpand(true);
        tabs.append(&tab);
        buttons.borrow_mut().push(tab);
    }
    outer.append(&tabs);
    outer.append(&body);
    outer.append(&api);
    outer.append(&cloud);
    api_tab(app, &api);
    nextcloud_tab(app, &cloud);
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

    // The Mac app's accent choices as dots; the first follows the desktop's accent color.
    let accents = ui::hbox(2);
    let dots: Rc<RefCell<Vec<(&str, gtk::Button)>>> = Rc::default();
    for choice in ACCENTS {
        let color = if choice == "system" { app.system_accent() } else { Rgb::token(choice) };
        let tip = if choice == "system" { "Use the desktop's accent color" } else { choice };
        let (a, all) = (app.clone(), dots.clone());
        let dot = ui::button(&ui::glyph(Glyph::Dot(color), 22), "bare accent", tip, move || {
            a.st.borrow_mut().accent = choice.into();
            a.save_settings();
            a.refresh();
            for (name, dot) in all.borrow().iter() {
                if *name == choice { dot.add_css_class("ob-on") } else { dot.remove_css_class("ob-on") }
            }
        });
        if choice == accent {
            dot.add_css_class("ob-on");
        }
        accents.append(&dot);
        dots.borrow_mut().push((choice, dot));
    }
    body.append(&field("Accent", &accents));

    // The app icons the binary carries: choosing one writes it where launchers look.
    let names: Vec<&str> = crate::assets::ICONS.iter().map(|(name, _)| *name).collect();
    let current = app.st.borrow().icon.clone();
    let wanted = if current.is_empty() { crate::assets::DEFAULT_ICON } else { &current };
    let choice = gtk::DropDown::from_strings(&names);
    choice.set_selected(names.iter().position(|name| *name == wanted).unwrap_or(0) as u32);
    choice.set_tooltip_text(Some("Launchers may show the new icon only after you log in again."));
    let a = app.clone();
    choice.connect_selected_notify(move |choice| {
        let Some(name) = names.get(choice.selected() as usize) else { return };
        match crate::assets::set_icon(name) {
            Ok(()) => {
                a.st.borrow_mut().icon = name.to_string();
                a.save_settings();
                a.refresh();
            }
            Err(error) => a.error(&format!("Couldn't write {}: {error}", crate::assets::icon_path().display())),
        }
    });
    body.append(&field("App icon", &choice));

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

/// Settings › API: which OpenProject server to sync with, the token, the sync label, and which
/// local project goes with which OpenProject project. All of it lives in the user's config
/// folder (`openproject.json`, the token in its own file, mode 600), never in the data or exports.
fn api_tab(app: &A, page: &gtk::Box) {
    use openboard_core::openproject::Settings;
    use openboard_core::openproject_http;

    let saved = Settings::load().unwrap_or_default();
    page.append(&ui::wrapped(
        "OpenProject. OpenBoard takes in the open work packages assigned to you, and sends out the \
         tasks you give the sync label in a linked project. Title, notes, status, priority, type, \
         due date, estimate, parent, and logged time then sync both ways.",
        "dim small",
        60,
    ));

    let url = gtk::Entry::new();
    url.set_text(&saved.url);
    url.set_placeholder_text(Some("https://openproject.example.com"));
    page.append(&field("Server", &url));

    let token = gtk::PasswordEntry::new();
    token.set_show_peek_icon(true);
    let has_token = saved.token().is_ok();
    token.set_placeholder_text(Some(if has_token { "Saved · paste to replace" } else { "Paste an API token" }));
    page.append(&field("Token", &token));
    page.append(&ui::wrapped(
        "Make one under My account › Access tokens › API. It is kept beside the settings, readable only by you.",
        "dim small",
        60,
    ));

    let label = gtk::Entry::new();
    label.set_text(if saved.label.is_empty() { "OpenProject" } else { &saved.label });
    page.append(&field("Sync label", &label));

    let lan = gtk::Entry::new();
    lan.set_text(&saved.lan_address);
    lan.set_placeholder_text(Some("Optional, like 10.0.0.20"));
    page.append(&field("Office address", &lan));
    page.append(&ui::wrapped(
        "The server's IP on the office network, used when its name doesn't resolve (a VPN off).",
        "dim small",
        60,
    ));

    let status =
        ui::wrapped(if saved.url.is_empty() { "Not set up." } else { "Saved. Test to sign in." }, "dim small", 60);
    let actions = ui::hbox(8);
    let (a, status_line, fields) =
        (app.clone(), status.clone(), (url.clone(), token.clone(), label.clone(), lan.clone()));
    actions.append(&ui::text_button("Save and test", "pill", move || {
        let mut settings = Settings::load().unwrap_or_default();
        settings.url = fields.0.text().trim().trim_end_matches('/').to_string();
        settings.label = fields.2.text().trim().to_string();
        if settings.label.is_empty() {
            settings.label = "OpenProject".into();
        }
        settings.lan_address = fields.3.text().trim().to_string();
        let pasted = fields.1.text().trim().to_string();
        let written = if pasted.is_empty() { Ok(()) } else { settings.save_token(&pasted) };
        if settings.token_file.is_empty() {
            settings.token_file = Settings::default_token_file().to_string_lossy().into_owned();
        }
        if let Err(error) = written.and_then(|_| settings.save()) {
            status_line.set_text(&error.to_string());
            return;
        }
        fields.1.set_text("");
        status_line.set_text("Signing in…");
        let (a, status_line) = (a.clone(), status_line.clone());
        glib::spawn_future_local(async move {
            let checked = gio::spawn_blocking(move || openproject_http::check(&settings)).await;
            match checked {
                Ok(Ok(name)) => {
                    status_line.set_text(&format!("Signed in as {name}. Syncing now."));
                    if let Some(sync) = &a.sync {
                        sync.request();
                    }
                    a.refresh();
                }
                Ok(Err(error)) => status_line.set_text(&error.to_string()),
                Err(_) => status_line.set_text("The check stopped unexpectedly."),
            }
        });
    }));
    let a = app.clone();
    actions.append(&ui::text_button("Sync now", "pill", move || {
        if let Some(sync) = &a.sync {
            sync.request();
        }
        a.refresh();
    }));
    page.append(&actions);
    page.append(&status);

    let title = ui::lbl("Linked projects", "strong");
    title.set_margin_top(8);
    page.append(&title);
    page.append(&ui::wrapped(
        "Work packages assigned to you get a project here on their own. Link one of yours to send its labeled tasks.",
        "dim small",
        60,
    ));
    let list = ui::vbox(6);
    page.append(&list);
    fill_links(app, &list, &status);
}

/// One row per project: its OpenProject link, or a field to make one.
fn fill_links(app: &A, list: &gtk::Box, status: &gtk::Label) {
    use openboard_core::openproject::{linked_projects, unlink_project};
    use openboard_core::openproject_http;

    ui::clear(list);
    let linked = linked_projects(&app.store).unwrap_or_default();
    for project in app.store.projects(false).unwrap_or_default() {
        let row = ui::hbox(8);
        let name = ui::lbl(&format!("{}  {}", project.key, project.name), "");
        name.set_hexpand(true);
        name.set_halign(gtk::Align::Start);
        name.set_ellipsize(gtk::pango::EllipsizeMode::End);
        row.append(&name);
        match linked.get(&project.id) {
            Some(remote) => {
                row.append(&ui::lbl(&format!("OpenProject #{remote}"), "dim small"));
                let (a, l, s, pid) = (app.clone(), list.clone(), status.clone(), project.id.clone());
                row.append(&ui::text_button("Unlink", "pill", move || {
                    if let Err(error) = unlink_project(&a.store, &pid) {
                        s.set_text(&error.to_string());
                    }
                    fill_links(&a, &l, &s);
                }));
            }
            None => {
                let target = gtk::Entry::new();
                target.set_placeholder_text(Some("identifier or id"));
                target.set_width_chars(14);
                target.set_max_width_chars(14);
                row.append(&target);
                let (a, l, s, pid) = (app.clone(), list.clone(), status.clone(), project.id.clone());
                row.append(&ui::text_button("Link", "pill", move || {
                    let wanted = target.text().trim().to_string();
                    if wanted.is_empty() {
                        return;
                    }
                    s.set_text("Linking…");
                    let (a, l, s, pid, store) = (a.clone(), l.clone(), s.clone(), pid.clone(), a.store.clone());
                    glib::spawn_future_local(async move {
                        let done = gio::spawn_blocking(move || openproject_http::link(&store, &pid, &wanted)).await;
                        match done {
                            Ok(Ok(name)) => s.set_text(&format!("Linked to {name}.")),
                            Ok(Err(error)) => s.set_text(&error.to_string()),
                            Err(_) => s.set_text("Linking stopped unexpectedly."),
                        }
                        fill_links(&a, &l, &s);
                        a.refresh();
                    });
                }));
            }
        }
        list.append(&row);
    }
}

/// Opens a web address in the browser.
pub fn open_url(app: &A, url: &str) {
    gtk::UriLauncher::new(url).launch(Some(&app.win), gio::Cancellable::NONE, |_| {});
}

/// Nextcloud: connect through the browser, where each person approves with their own account.
fn nextcloud_tab(app: &A, page: &gtk::Box) {
    use crate::nextcloud::{self, Account};
    let saved = Account::load();
    let url = gtk::Entry::new();
    url.set_text(&saved.url);
    url.set_placeholder_text(Some("https://cloud.example.com"));
    page.append(&field("Server", &url));
    let lan = gtk::Entry::new();
    lan.set_text(&saved.lan_address);
    lan.set_placeholder_text(Some("Optional, like 10.0.0.50"));
    page.append(&field("Office address", &lan));
    page.append(&ui::wrapped(
        "Connect opens Nextcloud in the browser: sign in and grant access. That gives this computer its own app \
         password, kept beside the settings and readable only by you; you see only the files your account can. \
         Cards then link files with Add file, and nothing is copied here.",
        "dim small",
        60,
    ));
    let status = ui::wrapped(
        &if saved.connected() { format!("Connected as {}.", saved.user) } else { "Not connected.".into() },
        "dim small",
        60,
    );
    let actions = ui::hbox(8);
    let (a, line, fields) = (app.clone(), status.clone(), (url.clone(), lan.clone()));
    actions.append(&ui::text_button("Connect", "pill", move || {
        let mut account = Account::load();
        account.url = fields.0.text().trim().trim_end_matches('/').to_string();
        account.lan_address = fields.1.text().trim().to_string();
        connect(&a, account, line.clone(), Rc::new(|| {}));
    }));
    let line = status.clone();
    actions.append(&ui::text_button("Disconnect", "pill", move || {
        let line = line.clone();
        glib::spawn_future_local(async move {
            let done = gio::spawn_blocking(|| nextcloud::disconnect(&mut Account::load())).await;
            line.set_text(match done {
                Ok(Ok(())) => "Disconnected. The app password is revoked.",
                Ok(Err(_)) | Err(_) => "Disconnected here; revoke it under Security in Nextcloud too.",
            });
        });
    }));
    page.append(&actions);
    page.append(&status);
}

/// Signs in through the browser and reports on `line`; `then` runs once connected.
fn connect(app: &A, mut account: crate::nextcloud::Account, line: gtk::Label, then: Rc<dyn Fn()>) {
    use crate::nextcloud;
    let a = app.clone();
    line.set_text("Opening Nextcloud…");
    glib::spawn_future_local(async move {
        let (url, lan) = (account.url.clone(), account.lan_address.clone());
        let pending = match gio::spawn_blocking(move || nextcloud::begin(&url, &lan)).await {
            Ok(Ok(pending)) => pending,
            Ok(Err(error)) => return line.set_text(&error),
            Err(_) => return line.set_text("Connecting stopped unexpectedly."),
        };
        open_url(&a, &pending.login);
        line.set_text("Sign in and grant access in the browser; this finishes on its own.");
        let done = gio::spawn_blocking(move || nextcloud::finish(&pending, &mut account).map(|_| account)).await;
        match done {
            Ok(Ok(account)) => {
                line.set_text(&format!("Connected as {}.", account.user));
                then();
            }
            Ok(Err(error)) => line.set_text(&error),
            Err(_) => line.set_text("Connecting stopped unexpectedly."),
        }
    });
}

/// Browse your Nextcloud files; `chosen` gets the picked file or folder and its link.
pub fn pick_file(app: &A, chosen: impl Fn(String, String) + 'static) {
    use crate::nextcloud::{self, Account};
    let (window, body) = modal(app, "Add file", 520);
    let place = ui::lbl("", "dim small");
    place.set_xalign(0.0);
    body.append(&place);
    let rows = ui::vbox(2);
    let list = rows.clone();
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .min_content_height(380)
        .child(&rows)
        .build();
    body.append(&scroller);
    window.present();

    type Open = Rc<RefCell<Option<Rc<dyn Fn(String)>>>>;
    let open: Open = Rc::default();
    let chosen: Rc<dyn Fn(String, String)> = Rc::new(chosen);
    let (handle, weak) = (open.clone(), window.downgrade());
    *open.borrow_mut() = Some(Rc::new(move |folder: String| {
        place.set_text(&format!("Files / {}", folder.trim_end_matches('/')));
        while let Some(child) = rows.first_child() {
            rows.remove(&child);
        }
        rows.append(&ui::lbl("Loading…", "dim"));
        let (rows, handle, chosen, weak) = (rows.clone(), handle.clone(), chosen.clone(), weak.clone());
        glib::spawn_future_local(async move {
            let account = Account::load();
            let (who, path) = (account.clone(), folder.clone());
            let listed =
                gio::spawn_blocking(move || nextcloud::list(&who, &path)).await.unwrap_or(Err("Stopped.".into()));
            while let Some(child) = rows.first_child() {
                rows.remove(&child);
            }
            let entries = match listed {
                Ok(entries) => entries,
                Err(error) => return rows.append(&ui::wrapped(&error, "dim", 60)),
            };
            let go = |target: String| {
                let handle = handle.clone();
                move || {
                    if let Some(open) = handle.borrow().clone() {
                        open(target.clone());
                    }
                }
            };
            if !folder.is_empty() {
                let parent =
                    folder.trim_end_matches('/').rsplit_once('/').map(|(p, _)| format!("{p}/")).unwrap_or_default();
                rows.append(&ui::button(&ui::lbl("‹ Up", ""), "bare", "", go(parent)));
            }
            if entries.is_empty() {
                rows.append(&ui::lbl("Empty folder.", "dim"));
            }
            for entry in entries {
                let row = ui::hbox(8);
                let name = ui::lbl(&format!("{}{}", if entry.folder { "▸ " } else { "" }, entry.name), "");
                name.set_hexpand(true);
                name.set_xalign(0.0);
                name.set_ellipsize(gtk::pango::EllipsizeMode::Middle);
                let pick = {
                    let (chosen, weak, link, title) =
                        (chosen.clone(), weak.clone(), account.link(&entry), entry.name.clone());
                    move || {
                        chosen(title.clone(), link.clone());
                        if let Some(window) = weak.upgrade() {
                            window.close();
                        }
                    }
                };
                if entry.folder {
                    let opener = ui::button(&name, "bare", "Open folder", go(entry.path.clone()));
                    opener.set_hexpand(true);
                    row.append(&opener);
                    row.append(&ui::text_button("Link", "pill", pick));
                } else {
                    let file = ui::button(&name, "bare", "Link this file", pick);
                    file.set_hexpand(true);
                    row.append(&file);
                }
                rows.append(&row);
            }
        });
    }));
    // The folder loader holds itself; let it go with the window.
    let held = open.clone();
    window.connect_close_request(move |_| {
        held.borrow_mut().take();
        glib::Propagation::Proceed
    });
    // Not connected yet: connect right here, then show the files.
    let account = Account::load();
    if !account.connected() {
        let note = ui::wrapped(
            if account.url.is_empty() {
                "Set the Nextcloud server in Settings › Nextcloud first."
            } else {
                "Connect opens Nextcloud in the browser: sign in and grant access, and your files show here."
            },
            "dim",
            60,
        );
        list.append(&note);
        if !account.url.is_empty() {
            let (a, line, open) = (app.clone(), note.clone(), open.clone());
            list.append(&ui::text_button("Connect", "pill", move || {
                let open = open.clone();
                let then: Rc<dyn Fn()> = Rc::new(move || {
                    if let Some(open) = open.borrow().clone() {
                        open(String::new());
                    }
                });
                connect(&a, Account::load(), line.clone(), then);
            }));
        }
        return;
    }
    if let Some(open) = open.borrow().clone() {
        open(String::new());
    }
}
