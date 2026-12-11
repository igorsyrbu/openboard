use super::fake::{Server, new_fields};
use super::*;
use crate::store::IN_MEMORY;
use std::sync::Arc;

fn settings() -> Settings {
    Settings {
        url: String::new(),
        token_file: String::new(),
        label: "OpenProject".into(),
        everyone: false,
        lan_address: String::new(),
    }
}

fn store() -> Arc<ProjectStore> {
    ProjectStore::open(IN_MEMORY.into()).unwrap()
}

fn only_project(store: &ProjectStore) -> crate::Project {
    let projects = store.projects(false).unwrap();
    assert_eq!(projects.len(), 1);
    projects[0].clone()
}

fn task_for(store: &ProjectStore, wp: i64) -> TaskItem {
    let (task_id, _) = linked_tasks(store).unwrap().into_iter().find(|(_, r)| *r == wp).unwrap();
    store.task(task_id).unwrap()
}

fn lane_named(store: &ProjectStore, project_id: &str, name: &str) -> Lane {
    store.lanes(project_id.into()).unwrap().into_iter().find(|l| l.name == name).unwrap()
}

#[test]
fn pulls_assigned_work_with_lanes_priorities_and_parents() {
    let (server, store) = (Server::new(), store());
    let epic = server.add("Launch v2", Fields { kind: 4, ..new_fields() });
    let child = server.add(
        "Copy check",
        Fields {
            status: 7,
            priority: 9,
            parent: Some(epic),
            due: Some("2026-12-20".into()),
            estimate: Some(150),
            description: "Bench first".into(),
            ..new_fields()
        },
    );
    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.pulled_new, 2);

    let project = only_project(&store);
    assert_eq!(project.name, "Website");
    let (epic_task, child_task) = (task_for(&store, epic), task_for(&store, child));
    assert_eq!(epic_task.kind, TaskKind::Feature);
    assert_eq!(epic_task.lane_id, lane_named(&store, &project.id, "New").id);
    assert_eq!(child_task.lane_id, lane_named(&store, &project.id, "In progress").id);
    assert_eq!(child_task.priority, Priority::High);
    assert_eq!(child_task.parent_id, Some(epic_task.id.clone()));
    assert_eq!((child_task.due_date.as_deref(), child_task.estimate_minutes), (Some("2026-12-20"), Some(150)));
    assert_eq!(child_task.notes, "Bench first");
    assert_eq!(store.labels(project.id).unwrap()[0].name, "OpenProject");
    assert_eq!(child_task.label_ids.len(), 1);

    // Nothing changed: the next sync sends and takes nothing.
    let again = sync(&store, &server, &settings()).unwrap();
    assert_eq!(again, Report::default());
    assert!(server.state.borrow().updates.is_empty());
}

#[test]
fn local_edits_go_out_and_server_edits_come_in() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Contact form", new_fields());
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    let done = lane_named(&store, &task.project_id, "Done");
    store.update_task(TaskItem { title: "Contact form wiring".into(), ..task.clone() }).unwrap();
    store.move_task(task.id.clone(), done.id, 0).unwrap();

    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.updated_there, 1);
    let sent = server.get(wp);
    assert_eq!((sent.fields.subject.as_str(), sent.fields.status), ("Contact form wiring", 12));
    assert_eq!(server.state.borrow().updates, [(wp, vec!["subject".to_string(), "status".to_string()])]);

    server.edit(wp, 2_000, |f| f.due = Some("2027-01-05".into()));
    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!((report.updated_here, report.updated_there), (1, 0));
    assert_eq!(task_for(&store, wp).due_date.as_deref(), Some("2027-01-05"));

    // History says who: you, what went out, and what came in from the server.
    let history = store.task_history(task.id.clone()).unwrap();
    let by = |field: &str| history.iter().find(|c| c.field == field).map(|c| (c.actor.as_str(), c.new_value.as_str()));
    assert_eq!(by("due date"), Some(("OpenProject", "2027-01-05")));
    assert_eq!(by("sent"), Some(("OpenBoard → OpenProject", "title, status")));
    assert_eq!(by("title").map(|c| c.0), Some(""));
    assert_eq!(by("created").map(|c| c.0), Some("OpenProject"));
}

#[test]
fn a_field_both_sides_changed_goes_to_the_later_change_and_history_keeps_the_other() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Footer", new_fields());
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    store.update_task(TaskItem { title: "Footer (local)".into(), ..task.clone() }).unwrap();
    server.edit(wp, i64::MAX / 2, |f| f.subject = "Footer (server)".into());

    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.conflicts, [format!("{}-1 subject: OpenProject kept", only_project(&store).key)]);
    assert_eq!(task_for(&store, wp).title, "Footer (server)");
    let history = store.task_history(task.id.clone()).unwrap();
    assert!(history.iter().any(|c| c.field.starts_with("subject (conflict") && c.old_value == "Footer (local)"));

    // Changed later here: this side wins and goes out.
    server.edit(wp, 5_000, |f| f.subject = "Old server title".into());
    store.update_task(TaskItem { title: "Newest".into(), ..task_for(&store, wp) }).unwrap();
    sync(&store, &server, &settings()).unwrap();
    assert_eq!(server.get(wp).fields.subject, "Newest");
}

#[test]
fn the_server_workflow_can_refuse_a_lane_move() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Camera calibration", new_fields());
    server.state.borrow_mut().workflow.insert(1, vec![7]); // New may only go to In progress
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    let todo = task.lane_id.clone();
    store.move_task(task.id.clone(), lane_named(&store, &task.project_id, "Done").id, 0).unwrap();

    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.workflow, [format!("{}-1: New → Closed not allowed", only_project(&store).key)]);
    assert_eq!(server.get(wp).fields.status, 1);
    assert_eq!(task_for(&store, wp).lane_id, todo, "the card goes back");
    assert_eq!(store.task_history(task.id.clone()).unwrap().iter().filter(|c| c.field == "workflow").count(), 1);

    // An allowed move goes through.
    store.move_task(task.id.clone(), lane_named(&store, &task.project_id, "In Progress").id, 0).unwrap();
    sync(&store, &server, &settings()).unwrap();
    assert_eq!(server.get(wp).fields.status, 7);
}

#[test]
fn two_lanes_on_one_status_are_not_a_change() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Review me", Fields { status: 7, ..new_fields() });
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    let review = store.create_lane(task.project_id.clone(), "Review".into(), TaskStatus::Doing).unwrap();
    store.move_task(task.id.clone(), review.id.clone(), 0).unwrap();
    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.updated_there, 0);
    assert_eq!(task_for(&store, wp).lane_id, review.id, "and the card stays in Review");
}

#[test]
fn labeled_tasks_in_linked_projects_go_out_with_their_parent() {
    let (server, store) = (Server::new(), store());
    let project = store.create_project("Launch".into()).unwrap();
    let label = store.create_label(project.id.clone(), "OpenProject".into(), "blue".into()).unwrap();
    let todo = lane_named(&store, &project.id, "To Do");
    let parent = store.create_task(todo.id.clone(), "Hull".into(), false).unwrap();
    let parent = store.set_task_labels(parent.id, vec![label.id.clone()]).unwrap();
    let child = store.create_task(todo.id.clone(), "O-rings".into(), false).unwrap();
    let child = store
        .update_task(TaskItem {
            parent_id: Some(parent.id.clone()),
            priority: Priority::Urgent,
            kind: TaskKind::Bug,
            ..child
        })
        .unwrap();
    store.set_task_labels(child.id.clone(), vec![label.id]).unwrap();
    store.create_task(todo.id, "Private note".into(), false).unwrap();

    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(
        report.unlinked,
        [format!("{0}-1 (link {0} first)", project.key), format!("{0}-2 (link {0} first)", project.key)]
    );
    assert_eq!(report.pushed_new, 0);

    link_project(&store, &project.id, 8).unwrap();
    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!(report.pushed_new, 2);
    let linked = linked_tasks(&store).unwrap();
    let (parent_wp, child_wp) = (server.get(linked[&parent.id]), server.get(linked[&child.id]));
    assert_eq!(child_wp.fields.parent, Some(parent_wp.id));
    assert_eq!((child_wp.fields.priority, child_wp.fields.kind, child_wp.fields.status), (10, 7, 1));
    assert_eq!(linked.len(), 2, "the unlabeled task stays local");
    assert_eq!(sync(&store, &server, &settings()).unwrap(), Report::default());
}

#[test]
fn time_goes_both_ways_once() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Homepage", new_fields());
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    store.log_time(task.id.clone(), 90, "2026-12-06".into(), "bench".into()).unwrap();
    server.state.borrow_mut().times.push(RemoteTime {
        id: 55,
        work_package: wp,
        spent_on: "2026-12-05".into(),
        minutes: 30,
        comment: "web".into(),
    });

    let report = sync(&store, &server, &settings()).unwrap();
    assert_eq!((report.time_sent, report.time_received), (1, 1));
    assert_eq!(server.state.borrow().times.iter().filter(|t| t.minutes == 90).count(), 1);
    let local: Vec<i64> = store.time_entries(task.id.clone()).unwrap().iter().filter_map(|e| e.minutes).collect();
    assert_eq!(local.iter().sum::<i64>(), 120);
    let again = sync(&store, &server, &settings()).unwrap();
    assert_eq!((again.time_sent, again.time_received), (0, 0));
}

#[test]
fn work_gone_from_the_server_leaves_the_task_unlinked() {
    let (server, store) = (Server::new(), store());
    let wp = server.add("Temporary", new_fields());
    sync(&store, &server, &settings()).unwrap();
    let task = task_for(&store, wp);
    server.state.borrow_mut().packages.remove(&wp);
    sync(&store, &server, &settings()).unwrap();
    assert!(linked_tasks(&store).unwrap().is_empty());
    assert_eq!(store.task(task.id.clone()).unwrap().title, "Temporary");
    assert_eq!(store.task_history(task.id).unwrap()[0].new_value, "gone from the server");
}

#[test]
fn reads_the_api_formats() {
    assert_eq!(iso_minutes("PT1H30M"), Some(90));
    assert_eq!(iso_minutes("P1DT2H"), Some(1560));
    assert_eq!(iso_minutes("PT0.5H"), Some(30));
    assert_eq!(iso_minutes("1h"), None);
    assert_eq!([iso_duration(90), iso_duration(120), iso_duration(45)], ["PT1H30M", "PT2H", "PT45M"]);
    assert_eq!(iso_millis("1970-01-01T00:00:00Z"), Some(0));
    assert_eq!(iso_millis("2026-12-06T18:00:00.250Z"), Some(1_796_580_000_250));
    assert_eq!(iso_millis("2026-12-06T21:00:00+03:00"), iso_millis("2026-12-06T18:00:00Z"));
}

#[test]
fn priorities_map_by_rank_both_ways() {
    let catalog = fake::catalog();
    for p in [Priority::NoPriority, Priority::Low, Priority::High, Priority::Urgent] {
        assert_eq!(local_priority(remote_priority(p, &catalog), &catalog), p);
    }
    assert_eq!(remote_priority(Priority::Medium, &catalog), 8);
}

#[test]
fn a_status_named_closed_is_done_even_without_is_closed() {
    let mut catalog = super::fake::catalog();
    catalog.statuses.iter_mut().find(|s| s.name == "Closed").unwrap().closed = false;
    let lane =
        |name: &str, status| Lane { id: name.into(), project_id: "p".into(), name: name.into(), status, sort_order: 0 };
    let lanes = [lane("To Do", TaskStatus::Todo), lane("Done", TaskStatus::Done)];
    assert_eq!(lane_for_status(12, &catalog, &lanes).as_deref(), Some("Done"));
    assert_eq!(status_for_lane(&lane("Bitti", TaskStatus::Done), &catalog), 12, "not Rejected");
    catalog.statuses.iter_mut().find(|s| s.id == 14).unwrap().closed = false;
    assert_eq!(lane_for_status(14, &catalog, &lanes).as_deref(), Some("Done"), "cancelled lands in Done");
    catalog.statuses.iter_mut().find(|s| s.id == 14).unwrap().name = "İptal edildi".into();
    assert_eq!(lane_for_status(14, &catalog, &lanes).as_deref(), Some("Done"), "Turkish İ");
}

#[test]
fn renamed_server_statuses_dont_move_cards_back_out() {
    let (mut server, store) = (Server::new(), store());
    let rejected = server.add("Wontfix", new_fields());
    let on_hold = server.add("Later", new_fields());
    sync(&store, &server, &settings()).unwrap();
    server.edit(rejected, i64::MAX / 2, |f| f.status = 14);
    server.edit(on_hold, i64::MAX / 2, |f| f.status = 13);
    sync(&store, &server, &settings()).unwrap();
    assert_eq!(task_for(&store, rejected).status, TaskStatus::Done);
    server.state.borrow_mut().updates.clear();
    // An admin renames the statuses and takes "closed" off Rejected.
    for (id, name) in [(14, "İptal edildi"), (13, "Beklemede")] {
        let status = server.catalog.statuses.iter_mut().find(|s| s.id == id).unwrap();
        status.name = name.into();
        status.closed = false;
    }
    sync(&store, &server, &settings()).unwrap();
    assert!(server.state.borrow().updates.is_empty(), "nothing moved here, so nothing goes out");
    let state = server.state.borrow();
    assert_eq!((state.packages[&rejected].fields.status, state.packages[&on_hold].fields.status), (14, 13));
}

#[test]
fn headings_become_modules_and_assignees_labels() {
    let (server, store) = (Server::new(), store());
    let heading = server.add("Tedarik Süreci", new_fields());
    let middle = server.add("Patent", Fields { parent: Some(heading), ..new_fields() });
    let leaf = server.add("BOM", Fields { parent: Some(middle), ..new_fields() });
    let alone = server.add("Loose end", new_fields());
    server.state.borrow_mut().packages.get_mut(&leaf).unwrap().assignee = Some("Dilek Çelik".into());
    sync(&store, &server, &settings()).unwrap();

    let project = only_project(&store);
    let module_of = |wp| {
        let id = task_for(&store, wp).module_id;
        store.modules(project.id.clone()).unwrap().into_iter().find(|m| Some(&m.id) == id.as_ref()).map(|m| m.name)
    };
    assert_eq!(module_of(heading).as_deref(), Some("Tedarik Süreci"));
    assert_eq!(module_of(leaf).as_deref(), Some("Tedarik Süreci"), "the top heading, not the nearest parent");
    assert_eq!(module_of(alone), None);
    let names = |wp| {
        let labels = store.labels(project.id.clone()).unwrap();
        let ids = task_for(&store, wp).label_ids;
        let mut names: Vec<String> = labels.into_iter().filter(|l| ids.contains(&l.id)).map(|l| l.name).collect();
        names.sort();
        names
    };
    assert_eq!(names(leaf), ["@Dilek Çelik", "OpenProject"]);

    // Reassigned on the server: the old name goes, the new one comes; nothing is sent back.
    server.edit(leaf, i64::MAX / 2, |_| {});
    server.state.borrow_mut().packages.get_mut(&leaf).unwrap().assignee = Some("Merve Özalp".into());
    sync(&store, &server, &settings()).unwrap();
    assert_eq!(names(leaf), ["@Merve Özalp", "OpenProject"]);
    assert!(server.state.borrow().updates.is_empty());
}

#[test]
fn lanes_follow_the_server_statuses_by_name_and_order() {
    let (server, store) = (Server::new(), store());
    let closed = server.add("Shipped", new_fields());
    let held = server.add("Waiting on parts", Fields { status: 13, ..new_fields() });
    let new = server.add("Fresh", new_fields());
    sync(&store, &server, &settings()).unwrap();
    server.edit(closed, i64::MAX / 2, |f| f.status = 12);
    sync(&store, &server, &settings()).unwrap();
    sync(&store, &server, &settings()).unwrap();

    let project = only_project(&store);
    let board: Vec<String> = store
        .lanes(project.id.clone())
        .unwrap()
        .into_iter()
        .filter(|l| l.status != TaskStatus::Backlog)
        .map(|l| l.name)
        .collect();
    // To Do and Done gave way to New and Closed; nothing is in progress, so that default stays.
    assert_eq!(board, ["New", "On hold", "Closed", "In Progress"]);
    for (wp, lane) in [(closed, "Closed"), (held, "On hold"), (new, "New")] {
        assert_eq!(task_for(&store, wp).lane_id, lane_named(&store, &project.id, lane).id);
    }
    assert_eq!(task_for(&store, closed).status, TaskStatus::Done);
    assert!(server.state.borrow().updates.is_empty(), "rearranging here sends nothing");
}
