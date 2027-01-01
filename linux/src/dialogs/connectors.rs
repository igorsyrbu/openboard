//! Settings › Connectors: every installed connector as a row that opens to its buttons, how it is
//! doing, and what its last run asked. The rules live in the core (`ConnectorHub`); what can take a
//! while (Validate, an action, reading a folder) runs off the main thread.

use std::cell::{Cell, RefCell};
use std::collections::{HashMap, HashSet};
use std::rc::Rc;
use std::sync::Arc;

use gtk::prelude::*;
use gtk::{gio, glib};
use gtk4 as gtk;
use openboard_core::CoreError;
use openboard_core::connector::app::{
    ConnectorActionInfo, ConnectorAnswer, ConnectorHub, ConnectorInfo, ConnectorProposal, ConnectorQuestion,
};

use super::{buttons, confirm_over, connector_settings, modal};
use crate::l10n::tr;
use crate::{A, App, ui};

/// What the app asks connectors besides their runs. Kept by the app, so a window opened again
/// meanwhile shows it too.
#[derive(Clone, Default, PartialEq)]
pub struct Calls {
    /// Connectors with a Validate, an action, or a removal going on.
    busy: HashSet<String>,
    /// What Validate or an action last answered, by connector.
    answers: HashMap<String, ConnectorAnswer>,
}

struct Manager {
    app: A,
    /// Says that `openboard connector serve` runs the connectors, while it does.
    served: gtk::Label,
    window: glib::WeakRef<gtk::Window>,
    list: gtk::Box,
    shown: RefCell<Vec<ConnectorInfo>>,
    /// The list couldn't be read, and the window says why.
    failed: Cell<bool>,
    rows: RefCell<Vec<Row>>,
    expanded: RefCell<HashSet<String>>,
    /// `App::connector_calls` as the rows show it.
    calls: RefCell<Calls>,
}

/// The parts of a row that follow the connector while it runs.
struct Row {
    dot: gtk::DrawingArea,
    spinner: gtk::Spinner,
    progress: gtk::ProgressBar,
    summary: gtk::Label,
    switch: gtk::Switch,
    switched: glib::SignalHandlerId,
    question: gtk::Box,
    /// The question `question` shows.
    asked: RefCell<Option<ConnectorQuestion>>,
    answer: gtk::Label,
    /// Validate and the actions: one at a time, and not during a run.
    calls: Vec<gtk::Button>,
    run: gtk::Button,
    stop: gtk::Button,
    more: gtk::MenuButton,
}

/// The connectors window, over Settings when it was opened from there.
pub(crate) fn show(app: &A, parent: Option<&gtk::Window>) {
    let (window, body) = modal(app, tr!("Connectors"), 580);
    window.set_resizable(true);
    window.set_default_height(520);
    if let Some(parent) = parent {
        window.set_transient_for(Some(parent));
    }
    let list = ui::vbox(10);
    let manager = Rc::new(Manager {
        app: app.clone(),
        served: ui::wrapped(tr!("`openboard connector serve` runs them now."), "dim small", 70),
        window: window.downgrade(),
        list: list.clone(),
        shown: RefCell::default(),
        failed: Cell::default(),
        rows: RefCell::default(),
        expanded: RefCell::default(),
        calls: RefCell::default(),
    });
    body.append(
        &gtk::ScrolledWindow::builder().child(&list).vexpand(true).hscrollbar_policy(gtk::PolicyType::Never).build(),
    );
    body.append(&manager.served);
    manager.take_over();
    body.append(&ui::wrapped(
        tr!(
            "A connector is a program in a folder, with a connector.json that says what it asks for. It runs as you, with only the permissions you agreed to."
        ),
        "dim small",
        70,
    ));
    let foot = ui::hbox(8);
    let a = app.clone();
    foot.append(&ui::text_button(tr!("Configure connectors…"), "pill", move || connector_settings::show(&a)));
    foot.append(&ui::spacer());
    let weak = Rc::downgrade(&manager);
    foot.append(&ui::text_button(tr!("Add Connector…"), "pill primary", move || {
        if let Some(manager) = weak.upgrade() {
            manager.choose();
        }
    }));
    body.append(&foot);

    // Rows that need a look open on their own.
    let list = app.hub.list().unwrap_or_default();
    manager.expanded.replace(list.into_iter().filter(|c| !c.attention.is_empty()).map(|c| c.id).collect());
    manager.load();
    let a = app.clone();
    window.connect_close_request(move |_| {
        // Read by now; an answer that comes later waits for the next window.
        a.connector_calls.borrow_mut().answers.clear();
        glib::Propagation::Proceed
    });
    window.present();
    // Keeps the manager for as long as its window is open. The list is a few small files, and reading
    // it also shows what the command changed, which the hub's `generation` doesn't count.
    glib::timeout_add_seconds_local(1, move || {
        if manager.open_window().is_none() {
            return glib::ControlFlow::Break;
        }
        if manager.take_over() {
            manager.load();
        }
        manager.load_if_changed();
        glib::ControlFlow::Continue
    });
}

impl Manager {
    /// The window, until it closes.
    fn open_window(&self) -> Option<gtk::Window> {
        self.window.upgrade().filter(|window| window.is_visible())
    }

    fn tell(&self, message: &str) {
        match self.open_window() {
            Some(window) => gtk::AlertDialog::builder().message(message).modal(true).build().show(Some(&window)),
            None => self.app.error(message),
        }
    }

    /// Runs the connectors from here on if `openboard connector serve` did and has stopped.
    fn take_over(&self) -> bool {
        let runs = &self.app.runs_connectors;
        let taken = !runs.get() && self.app.hub.start();
        runs.set(runs.get() || taken);
        self.served.set_visible(!runs.get());
        taken
    }

    /// Leaves the rows alone when nothing changed, so selected text stays selected.
    fn load_if_changed(self: &Rc<Self>) {
        let same = !self.failed.get() && self.app.hub.list().is_ok_and(|list| *self.shown.borrow() == list);
        if !same || *self.calls.borrow() != *self.app.connector_calls.borrow() {
            self.load();
        }
    }

    /// Reads the connectors and updates their rows in place, so an open menu or the focus stays. Rows
    /// are built again only when a connector came, went, or was updated.
    fn load(self: &Rc<Self>) {
        let list = self.app.hub.list();
        self.failed.set(list.is_err());
        let list = match list {
            Ok(list) => list,
            Err(error) => {
                ui::clear(&self.list);
                self.rows.borrow_mut().clear();
                self.shown.borrow_mut().clear();
                self.list.append(&ui::wrapped(&error.to_string(), "dim", 60));
                return;
            }
        };
        let shown = self.shown.borrow();
        let same = !list.is_empty()
            && shown.len() == list.len()
            && shown.iter().zip(&list).all(|(old, new)| same_parts(old, new));
        drop(shown);
        self.shown.replace(list);
        if same { self.update() } else { self.build() }
    }

    fn update(&self) {
        self.calls.replace(self.app.connector_calls.borrow().clone());
        for (row, info) in self.rows.borrow().iter().zip(self.shown.borrow().iter()) {
            row.update(&self.app, info);
        }
    }

    fn build(self: &Rc<Self>) {
        ui::clear(&self.list);
        let rows = self.shown.borrow().iter().map(|info| self.row(info)).collect::<Vec<_>>();
        if rows.is_empty() {
            self.list.append(&ui::wrapped(
                tr!(
                    "Connectors keep OpenBoard in step with your other devices and the services you use. Add one from its folder."
                ),
                "dim",
                60,
            ));
        }
        self.rows.replace(rows);
        self.update();
    }

    fn info(&self, id: &str) -> Option<ConnectorInfo> {
        self.shown.borrow().iter().find(|info| info.id == id).cloned()
    }

    /// `f` with this manager and the connector as it is when called, for a button of its row.
    fn on(self: &Rc<Self>, id: &str, f: impl Fn(&Rc<Manager>, ConnectorInfo) + 'static) -> Box<dyn Fn()> {
        let (weak, id) = (Rc::downgrade(self), id.to_string());
        Box::new(move || {
            if let Some(manager) = weak.upgrade()
                && let Some(info) = manager.info(&id)
            {
                f(&manager, info);
            }
        })
    }

    fn row(self: &Rc<Self>, info: &ConnectorInfo) -> Row {
        let id = &info.id;
        let card = ui::vbox(10);
        card.add_css_class("ob-inner");

        let titles = ui::vbox(3);
        let name = ui::hbox(6);
        name.append(&ui::lbl(&info.name, "strong"));
        name.append(&ui::lbl(&info.version, "dim small"));
        let dot = ui::glyph(ui::Glyph::Dot(ui::Rgb::token("orange")), 10);
        dot.set_tooltip_text(Some(tr!("Needs a look")));
        name.append(&dot);
        titles.append(&name);
        let state = ui::hbox(6);
        let spinner = gtk::Spinner::new();
        let progress = gtk::ProgressBar::new();
        progress.add_css_class("ob-short");
        progress.set_valign(gtk::Align::Center);
        let summary = ui::lbl("", "dim small");
        summary.set_hexpand(true);
        state.append(&spinner);
        state.append(&progress);
        state.append(&summary);
        titles.append(&state);
        titles.set_margin_start(6);
        titles.set_margin_end(6);

        let details = ui::vbox(10);
        let expander = gtk::Expander::new(None);
        expander.set_label_widget(Some(&titles));
        expander.set_hexpand(true);
        expander.set_expanded(self.expanded.borrow().contains(id));
        details.set_visible(expander.is_expanded());
        let (weak, key, shown) = (Rc::downgrade(self), id.clone(), details.clone());
        expander.connect_expanded_notify(move |expander| {
            shown.set_visible(expander.is_expanded());
            if let Some(manager) = weak.upgrade() {
                let mut expanded = manager.expanded.borrow_mut();
                if expander.is_expanded() {
                    expanded.insert(key.clone())
                } else {
                    expanded.remove(&key)
                };
            }
        });

        let switch = gtk::Switch::new();
        switch.set_valign(gtk::Align::Center);
        switch.update_property(&[gtk::accessible::Property::Label(&info.name)]);
        let (weak, key) = (Rc::downgrade(self), id.clone());
        let switched = switch.connect_active_notify(move |switch| {
            let Some(manager) = weak.upgrade() else { return };
            if let Err(error) = manager.app.hub.set_enabled(key.clone(), switch.is_active(), None) {
                manager.tell(&error.to_string());
            }
            // Later: the switch finishes its own change after this, over a set back made here.
            glib::idle_add_local_once(move || manager.load());
        });
        let head = ui::hbox(8);
        head.append(&expander);
        head.append(&switch);
        card.append(&head);

        if !info.project_settings.is_empty() {
            details.append(&ui::wrapped(tr!("Use the CLI for per-project settings."), "dim small", 60));
        }
        let question = ui::vbox(4);
        question.set_visible(false);
        details.append(&question);
        let answer = ui::wrapped("", "", 60);
        answer.set_selectable(true);
        details.append(&answer);

        let mut calls = Vec::new();
        if info.check {
            calls.push(ui::text_button(tr!("Validate"), "pill", self.on(id, |m, info| m.validate(&info))));
        }
        for action in &info.actions {
            let (label, action) = (action.label.clone(), action.clone());
            calls.push(ui::text_button(&label, "pill", self.on(id, move |m, info| m.act(&info, &action))));
        }
        let actions = gtk::FlowBox::new();
        actions.set_selection_mode(gtk::SelectionMode::None);
        actions.set_column_spacing(6);
        actions.set_row_spacing(6);
        actions.set_max_children_per_line(6);
        actions.set_hexpand(true);
        actions.set_halign(gtk::Align::Start);
        actions.add_css_class("ob-actions");
        for button in &calls {
            // The box's own cell would be a second Tab stop around the button.
            let cell = gtk::FlowBoxChild::new();
            cell.set_focusable(false);
            cell.set_halign(gtk::Align::Start);
            cell.set_child(Some(button));
            actions.append(&cell);
        }
        let start = self.on(id, |m, info| {
            m.app.connector_calls.borrow_mut().answers.remove(&info.id);
            if let Err(error) = m.app.hub.run_now(info.id) {
                m.tell(&error.to_string());
            }
            m.load();
        });
        let run = ui::text_button(tr!("Run now"), "pill primary", start);
        let stop = ui::text_button(tr!("Stop"), "pill", self.on(id, |m, info| m.app.hub.stop_run(info.id)));
        let permissions = self.on(id, |m, info| {
            let means: Vec<&str> = info.permissions.iter().map(|p| p.means.as_str()).collect();
            let title = tr!("What {0} can do", info.name);
            let dialog = gtk::AlertDialog::builder().message(title).detail(means.join("\n")).modal(true).build();
            dialog.show(m.open_window().as_ref());
        });
        let mut items = vec![
            ui::item(tr!("Show Log"), self.on(id, |m, info| m.log(&info))),
            ui::item(tr!("Show Permissions…"), permissions),
            ui::item(tr!("Open folder"), self.on(id, |m, info| m.open_folder(&info.folder))),
        ];
        if is_web_link(&info.homepage) {
            let open = self.on(id, |m, info| {
                let window = m.open_window();
                gtk::UriLauncher::new(&info.homepage).launch(window.as_ref(), gio::Cancellable::NONE, |_| {});
            });
            items.push(ui::item(tr!("Open Homepage"), open));
        }
        items.push(ui::item(tr!("Reset…"), self.on(id, |m, info| m.reset(&info))));
        items.push(ui::item(tr!("Remove…"), self.on(id, |m, info| m.remove(&info))));
        let more = ui::menu_button(&ui::icon("dots"), tr!("More"), items);

        let foot = ui::hbox(6);
        foot.append(&actions);
        run.set_valign(gtk::Align::Start);
        stop.set_valign(gtk::Align::Start);
        more.set_valign(gtk::Align::Start);
        foot.append(&run);
        foot.append(&stop);
        foot.append(&more);
        details.append(&foot);
        card.append(&details);
        self.list.append(&card);
        Row {
            dot,
            spinner,
            progress,
            summary,
            switch,
            switched,
            question,
            asked: RefCell::default(),
            answer,
            calls,
            run,
            stop,
            more,
        }
    }

    /// Runs `work` off the main thread; the connector's buttons wait for it, also in a window opened
    /// again meanwhile. `done` gets what it answered.
    fn call<T: Send + 'static>(
        self: &Rc<Self>,
        id: &str,
        work: impl FnOnce(&ConnectorHub, String) -> T + Send + 'static,
        done: impl FnOnce(&Rc<Self>, T) + 'static,
    ) {
        if !self.app.connector_calls.borrow_mut().busy.insert(id.to_string()) {
            return;
        }
        self.app.connector_calls.borrow_mut().answers.remove(id);
        self.load();
        let (manager, hub, id) = (self.clone(), Arc::clone(&self.app.hub), id.to_string());
        glib::spawn_future_local(async move {
            let own = id.clone();
            let result = gio::spawn_blocking(move || work(&hub, own)).await;
            manager.app.connector_calls.borrow_mut().busy.remove(&id);
            if let Ok(result) = result {
                done(&manager, result);
            }
            if manager.open_window().is_some() {
                manager.load();
            }
        });
    }

    /// `call` for what mustn't stop halfway: an app closed meanwhile ends after it.
    fn call_to_the_end<T: Send + 'static>(
        self: &Rc<Self>,
        id: &str,
        work: impl FnOnce(&ConnectorHub, String) -> T + Send + 'static,
        done: impl FnOnce(&Rc<Self>, T) + 'static,
    ) {
        let held = self.app.win.application().map(|application| application.hold());
        self.call(id, work, move |manager, result| {
            done(manager, result);
            drop(held);
        });
    }

    fn answered(&self, id: String, result: Result<ConnectorAnswer, CoreError>) {
        let answer = result.unwrap_or_else(|error| ConnectorAnswer {
            ok: false,
            message: error.to_string(),
            setting: String::new(),
        });
        self.app.connector_calls.borrow_mut().answers.insert(id, answer);
    }

    fn validate(self: &Rc<Self>, info: &ConnectorInfo) {
        let id = info.id.clone();
        self.call(&info.id, |hub, id| hub.check(id), move |m, result| m.answered(id, result));
    }

    /// Runs an action, after asking for the file or folder it wants.
    fn act(self: &Rc<Self>, info: &ConnectorInfo, action: &ConnectorActionInfo) {
        let (manager, id, name) = (self.clone(), info.id.clone(), action.id.clone());
        let run = move |input: Option<String>| {
            let own = id.clone();
            manager.call(&id, move |hub, id| hub.run_action(id, name, input), move |m, r| m.answered(own, r));
        };
        if action.input.is_empty() {
            return run(None);
        }
        let dialog = gtk::FileDialog::builder().title(action.label.trim_end_matches('…')).build();
        let chosen = move |file: Result<gio::File, glib::Error>| {
            if let Some(path) = file.ok().and_then(|file| file.path()) {
                run(Some(path.to_string_lossy().into_owned()));
            }
        };
        let window = self.open_window();
        if action.input == "folder" {
            dialog.select_folder(window.as_ref(), gio::Cancellable::NONE, chosen);
        } else {
            dialog.open(window.as_ref(), gio::Cancellable::NONE, chosen);
        }
    }

    fn reset(self: &Rc<Self>, info: &ConnectorInfo) {
        let detail = tr!(
            "Its settings, saved secrets, and what it keeps on this computer (such as how far it has synced) are deleted, and it's turned off, as when it was just added. Work items stay."
        );
        let (manager, id, name) = (self.clone(), info.id.clone(), info.name.clone());
        let go =
            move || manager.call_to_the_end(&id, |hub, id| hub.reset(id), move |m, result| m.tidied(&name, result));
        confirm_over(
            self.open_window().as_ref(),
            &tr!("Reset {0}?", info.name),
            &with_tidy_note(detail, info),
            tr!("Reset"),
            go,
        );
    }

    fn remove(self: &Rc<Self>, info: &ConnectorInfo) {
        let detail = tr!("Its settings and saved secrets on this computer are deleted. Work items it made stay.");
        let (manager, id, name) = (self.clone(), info.id.clone(), info.name.clone());
        let go =
            move || manager.call_to_the_end(&id, |hub, id| hub.remove(id), move |m, result| m.tidied(&name, result));
        confirm_over(
            self.open_window().as_ref(),
            &tr!("Remove {0}?", info.name),
            &with_tidy_note(detail, info),
            tr!("Remove"),
            go,
        );
    }

    /// Reset and Remove happen even when the connector couldn't tidy up outside OpenBoard; that shows.
    fn tidied(&self, name: &str, result: Result<String, CoreError>) {
        match result {
            Ok(untidy) if untidy.is_empty() => {}
            Ok(untidy) => self.tell(&tr!("{0} couldn't tidy up outside OpenBoard: {1}", name, untidy)),
            Err(error) => self.tell(&error.to_string()),
        }
    }

    fn open_folder(self: &Rc<Self>, folder: &str) {
        let launcher = gtk::FileLauncher::new(Some(&gio::File::for_path(folder)));
        let manager = self.clone();
        launcher.launch(self.open_window().as_ref(), gio::Cancellable::NONE, move |result| {
            if let Err(error) = result {
                manager.tell(&format!("{}: {error}", tr!("Couldn’t open folder")));
            }
        });
    }

    fn log(&self, info: &ConnectorInfo) {
        let text = match self.app.hub.log(info.id.clone()) {
            Ok(text) => text,
            Err(error) => return self.tell(&error.to_string()),
        };
        let (window, body) = modal(&self.app, &tr!("{0} log", info.name), 640);
        window.set_transient_for(self.open_window().as_ref());
        window.set_resizable(true);
        window.set_default_height(420);
        let view = gtk::TextView::new();
        view.set_editable(false);
        view.set_cursor_visible(false);
        view.set_monospace(true);
        view.set_wrap_mode(gtk::WrapMode::WordChar);
        view.add_css_class("ob-notes");
        let buffer = view.buffer();
        buffer.set_text(if text.is_empty() { tr!("Nothing logged yet.") } else { &text });
        body.append(&gtk::ScrolledWindow::builder().child(&view).vexpand(true).build());
        let foot = ui::hbox(8);
        foot.append(&ui::spacer());
        let clipboard = window.clipboard();
        foot.append(&ui::text_button(tr!("Copy"), "pill", move || clipboard.set_text(&text)));
        body.append(&foot);
        window.present();
        // The newest lines are at the end.
        buffer.place_cursor(&buffer.end_iter());
        view.scroll_to_mark(&buffer.get_insert(), 0.0, false, 0.0, 0.0);
    }

    fn choose(self: &Rc<Self>) {
        let title = tr!("Choose a connector's folder: the one with connector.json in it.");
        let dialog = gtk::FileDialog::builder().title(title).build();
        let manager = self.clone();
        dialog.select_folder(self.open_window().as_ref(), gio::Cancellable::NONE, move |file| {
            if let Some(path) = file.ok().and_then(|file| file.path()) {
                manager.review(path.to_string_lossy().into_owned());
            }
        });
    }

    /// Shows what the connector in `folder` asks for, and adds it once agreed to.
    fn review(self: &Rc<Self>, folder: String) {
        let (manager, hub) = (self.clone(), Arc::clone(&self.app.hub));
        glib::spawn_future_local(async move {
            let path = folder.clone();
            match gio::spawn_blocking(move || hub.inspect(path)).await {
                Ok(Ok(proposal)) => manager.propose(folder, proposal),
                Ok(Err(error)) => manager.tell(&error.to_string()),
                Err(_) => {}
            }
        });
    }

    fn propose(self: &Rc<Self>, folder: String, proposal: ConnectorProposal) {
        let Some(parent) = self.open_window() else { return };
        let update = proposal.installed_version.is_some();
        let title = if update { tr!("Update {0}?", proposal.name) } else { tr!("Add {0}?", proposal.name) };
        let (window, body) = modal(&self.app, &title, 440);
        window.set_transient_for(Some(&parent));
        body.append(&ui::wrapped(&title, "title", 40));
        body.append(&ui::wrapped(&byline(&proposal), "dim", 55));
        let able = if update { tr!("It keeps its settings. It will be able to:") } else { tr!("It will be able to:") };
        body.append(&ui::wrapped(able, "", 55));
        for permission in &proposal.permissions {
            let row = ui::hbox(8);
            row.append(&ui::lbl("•", "dim"));
            row.append(&ui::wrapped(&permission.means, "", 50));
            if permission.is_new && update {
                row.append(&ui::chip(None, tr!("New"), "").0);
            }
            body.append(&row);
        }
        body.append(&ui::wrapped(
            tr!("It runs as a program on this computer, as you. Add connectors only from people you trust."),
            "dim small",
            60,
        ));
        let (weak, manager, once) = (window.downgrade(), self.clone(), Cell::new(false));
        body.append(&buttons(&window, if update { tr!("Update") } else { tr!("Add Connector") }, move || {
            if once.replace(true) {
                return;
            }
            if let Some(window) = weak.upgrade() {
                window.close();
            }
            manager.add(folder.clone(), proposal.clone());
        }));
        window.present();
    }

    /// Adds the connector if its folder still asks for what was agreed to.
    fn add(self: &Rc<Self>, folder: String, agreed: ConnectorProposal) {
        let id = agreed.id.clone();
        if self.app.connector_calls.borrow().busy.contains(&id) {
            return self.tell(&tr!("{0} is busy. Add it again when it's done.", agreed.name));
        }
        self.call(
            &id,
            move |hub, _| {
                if hub.inspect(folder.clone())? != agreed {
                    return Ok(None);
                }
                hub.add(folder).map(Some)
            },
            |m, result: Result<Option<ConnectorInfo>, CoreError>| match result {
                Ok(Some(added)) => {
                    m.expanded.borrow_mut().insert(added.id);
                    // Builds the rows again, this one open.
                    m.shown.borrow_mut().clear();
                }
                Ok(None) => m.tell(tr!("The connector changed after you reviewed it. Add it again.")),
                Err(error) => m.tell(&error.to_string()),
            },
        );
    }
}

impl Row {
    fn update(&self, app: &App, info: &ConnectorInfo) {
        let calls = app.connector_calls.borrow();
        let (busy, answer) = (calls.busy.contains(&info.id), calls.answers.get(&info.id));
        let progress = info.progress.filter(|_| info.running);
        let working = (info.running || busy) && progress.is_none();
        self.dot.set_visible(!info.attention.is_empty());
        self.spinner.set_visible(working);
        self.spinner.set_spinning(working);
        self.progress.set_visible(progress.is_some());
        self.progress.set_fraction(progress.unwrap_or(0.0));
        let said = summary(info);
        self.summary.set_text(&said);
        self.summary.set_tooltip_text(Some(&said));
        self.switch.block_signal(&self.switched);
        self.switch.set_active(info.enabled);
        self.switch.unblock_signal(&self.switched);

        // Built again only for another question, so selecting its command to copy it isn't undone.
        let asked = info.question.as_ref().filter(|_| !info.running && !busy);
        if self.asked.borrow().as_ref() != asked {
            self.ask(app, info, asked);
            self.asked.replace(asked.cloned());
        }

        self.answer.set_visible(answer.is_some_and(|answer| !answer.message.is_empty()));
        if let Some(answer) = answer {
            self.answer.set_text(&answer.message);
            if answer.ok {
                self.answer.remove_css_class("ob-missing-text");
            } else {
                self.answer.add_css_class("ob-missing-text");
            }
        }

        for button in &self.calls {
            button.set_sensitive(!busy && !info.running);
        }
        // The hub stops only the runs it started; an action goes on to its end.
        let stoppable = info.running && !busy;
        self.stop.set_visible(stoppable);
        self.run.set_visible(!stoppable);
        self.run.set_sensitive(app.runs_connectors.get() && !busy && info.missing.is_empty());
        self.switch.set_sensitive(!busy);
        self.more.set_sensitive(!busy);
    }

    fn ask(&self, app: &App, info: &ConnectorInfo, asked: Option<&ConnectorQuestion>) {
        ui::clear(&self.question);
        self.question.set_visible(asked.is_some());
        let Some(asked) = asked else { return };
        self.question.append(&ui::wrapped(&asked.title, "strong", 60));
        if !asked.message.is_empty() {
            self.question.append(&ui::wrapped(&asked.message, "dim", 60));
        }
        self.question.append(&ui::wrapped(tr!("Answer with one of these commands:"), "dim small", 60));
        for choice in &asked.choices {
            let command = answer_command(&app.store_path, &info.id, &choice.action);
            let line = ui::wrapped(&format!("{}: {command}", choice.label), "small", 70);
            line.set_selectable(true);
            self.question.append(&line);
        }
    }
}

/// Whether a row built for `old` still fits `new`; the rest of a row is updated in place.
fn same_parts(old: &ConnectorInfo, new: &ConnectorInfo) -> bool {
    let texts = |info: &ConnectorInfo| [&info.id, &info.name, &info.version, &info.homepage].map(String::clone);
    texts(old) == texts(new)
        && old.check == new.check
        && old.actions == new.actions
        && old.project_settings.is_empty() == new.project_settings.is_empty()
}

/// The command that answers a connector's question, for the store this window shows.
fn answer_command(store: &str, id: &str, action: &str) -> String {
    let store = if store == openboard_core::cli::default_store() {
        String::new()
    } else {
        format!(" --store {}", glib::shell_quote(store).to_string_lossy())
    };
    format!("openboard{store} connector run {id} --action {action}")
}

/// What the row says under the name: running now, why it needs a look, or how the last run went.
fn summary(info: &ConnectorInfo) -> String {
    if info.running {
        return if info.live_status.is_empty() { tr!("Running…").into() } else { info.live_status.clone() };
    }
    if !info.attention.is_empty() {
        return info.attention.clone();
    }
    if !info.missing.is_empty() {
        return tr!("Needs {0}", info.missing.join(", "));
    }
    let Some(run) = &info.last_run else {
        let on = info.enabled || !info.projects.is_empty();
        return if on { tr!("Not run yet") } else { tr!("Off") }.into();
    };
    let said = [run.error.as_str(), run.status.as_str(), tr!("Completed")];
    let said = said.into_iter().find(|text| !text.is_empty()).unwrap_or_default();
    format!("{said} · {}", ui::stamp(run.ended_at))
}

/// "0.1.0 → 0.2.0 · OpenBoard"
fn byline(proposal: &ConnectorProposal) -> String {
    let mut line = proposal.version.clone();
    if let Some(installed) = &proposal.installed_version {
        line = format!("{installed} → {line}");
    }
    if !proposal.author.is_empty() {
        line += &format!(" · {}", proposal.author);
    }
    line
}

/// For a connector that tidies up outside OpenBoard first, like S3 Sync leaving the bucket's list.
fn with_tidy_note(detail: &str, info: &ConnectorInfo) -> String {
    if info.on_remove && info.missing.is_empty() {
        return format!("{detail} {}", tr!("It tidies up outside OpenBoard first, which can take a few seconds."));
    }
    detail.to_string()
}

/// A manifest's homepage is any text; only a web address is opened.
fn is_web_link(link: &str) -> bool {
    glib::Uri::parse(link, glib::UriFlags::NONE).is_ok_and(|uri| {
        matches!(uri.scheme().as_str(), "http" | "https") && uri.host().is_some_and(|host| !host.is_empty())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::ProjectStore;

    #[test]
    fn a_row_says_the_most_pressing_thing() {
        let root = std::env::temp_dir().join(format!("openboard-linux-connectors-{}", std::process::id()));
        let folder = root.join("source");
        std::fs::create_dir_all(&folder).unwrap();
        let manifest = r#"{"id": "demo", "name": "Demo", "version": "1.0.0", "run": {"linux": "run", "macos": "run"},
            "mode": "manual", "permissions": ["read"], "contract": 1}"#;
        std::fs::write(folder.join("connector.json"), manifest).unwrap();
        std::fs::write(folder.join("run"), "#!/bin/sh\n").unwrap();
        let path = root.join("test.sqlite").to_string_lossy().into_owned();
        let hub = ConnectorHub::new(ProjectStore::open(path.clone()).unwrap(), path);

        let mut info = hub.add(folder.to_string_lossy().into_owned()).unwrap();
        assert_eq!(summary(&info), "Off");
        hub.set_enabled("demo".into(), true, None).unwrap();
        info = hub.get("demo".into()).unwrap();
        assert_eq!(summary(&info), "Not run yet");
        info.missing = vec!["Bucket".into(), "Region".into()];
        assert_eq!(summary(&info), "Needs Bucket, Region");
        info.attention = "Bucket unreachable".into();
        assert_eq!(summary(&info), "Bucket unreachable");
        info.running = true;
        assert_eq!(summary(&info), "Running…");
        info.live_status = "Sending 3 changes".into();
        assert_eq!(summary(&info), "Sending 3 changes");

        // An update can bring other buttons under the same version.
        let mut updated = info.clone();
        updated.live_status.clear();
        assert!(same_parts(&info, &updated));
        updated.check = !info.check;
        assert!(!same_parts(&info, &updated));
        std::fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn a_question_is_answered_in_the_store_shown() {
        let shown = answer_command(&openboard_core::cli::default_store(), "s3", "send");
        assert_eq!(shown, "openboard connector run s3 --action send");
        let other = answer_command("/tmp/my board.sqlite", "s3", "send");
        assert_eq!(other, "openboard --store '/tmp/my board.sqlite' connector run s3 --action send");
    }

    #[test]
    fn only_web_addresses_open() {
        assert!(is_web_link("https://example.com/a"));
        for link in ["", "example.com", "file:///etc/passwd", "javascript:alert(1)", "https://"] {
            assert!(!is_web_link(link), "{link}");
        }
    }
}
