import OpenBoardCore
import XCTest
@testable import OpenBoard

final class FilterAutoAssignTests: XCTestCase {
    @MainActor private func makeModel() throws -> (AppModel, Project, Project, Lane, TaskLabel, TaskLabel, Module, () -> Void) {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Filtered")
        let otherProject = try store.createProject(name: "Other")
        let todo = try XCTUnwrap(store.lanes(projectId: project.id).first { $0.status == .todo })
        let bug = try store.createLabel(projectId: project.id, name: "Bug", color: "red")
        let design = try store.createLabel(projectId: project.id, name: "Design", color: "pink")
        let launch = try store.createModule(projectId: project.id, name: "Launch", description: "")
        let suite = "OpenBoard-filter-auto-assign-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let model = AppModel(store: store, storePath: ":memory:", defaults: defaults)
        model.destination = .project(project.id)
        return (model, project, otherProject, todo, bug, design, launch, {
            defaults.removePersistentDomain(forName: suite)
        })
    }

    @MainActor func testBeginNewTaskAndCreateSeedLabelAndModuleFilters() throws {
        let (model, _, _, todo, bug, design, launch, cleanup) = try makeModel()
        defer { cleanup() }

        // Single label filter
        model.showWorkItems(label: bug)
        model.beginNewTask(in: todo)
        var draft = try XCTUnwrap(model.taskDraft)
        XCTAssertEqual(draft.labelIDs, [bug.id])
        XCTAssertNil(draft.moduleID)
        draft.title = "Sheet bug"
        XCTAssertTrue(model.create(draft))
        let sheetBug = try XCTUnwrap(model.tasks.first { $0.title == "Sheet bug" })
        XCTAssertEqual(Set(sheetBug.labelIds), [bug.id])
        XCTAssertTrue(model.matchesFilters(sheetBug))

        // Multiple labels + module filter, ignoring unknown label ID
        model.labelFilter = [bug.id, design.id, "stale-label"]
        model.moduleFilter = launch.id
        model.beginNewTask(in: todo)
        draft = try XCTUnwrap(model.taskDraft)
        XCTAssertEqual(draft.labelIDs, [bug.id, design.id])
        XCTAssertEqual(draft.moduleID, launch.id)
        draft.title = "Sheet multi"
        XCTAssertTrue(model.create(draft))
        let sheetMulti = try XCTUnwrap(model.tasks.first { $0.title == "Sheet multi" })
        XCTAssertEqual(Set(sheetMulti.labelIds), [bug.id, design.id])
        XCTAssertEqual(sheetMulti.moduleId, launch.id)
        XCTAssertTrue(model.matchesFilters(sheetMulti))

        // No filters -> empty labelIDs and nil moduleID
        model.clearFilters()
        model.beginNewTask(in: todo)
        draft = try XCTUnwrap(model.taskDraft)
        XCTAssertTrue(draft.labelIDs.isEmpty)
        XCTAssertNil(draft.moduleID)
    }

    @MainActor func testInlineAddTaskAppliesActiveFiltersOnlyForSelectedProject() throws {
        let (model, _, otherProject, todo, bug, design, launch, cleanup) = try makeModel()
        defer { cleanup() }

        model.labelFilter = [bug.id, design.id, "stale-label"]
        model.moduleFilter = launch.id
        XCTAssertTrue(model.addTask(titled: "Inline filtered", in: todo))
        let created = try XCTUnwrap(model.tasks.first { $0.title == "Inline filtered" })
        XCTAssertEqual(Set(created.labelIds), [bug.id, design.id])
        XCTAssertEqual(created.moduleId, launch.id)
        XCTAssertTrue(model.matchesFilters(created))

        // Creating in a lane from another project must not leak the selected project's filters.
        let otherTodo = try XCTUnwrap(model.lanes(forProject: otherProject.id).first { $0.status == .todo })
        XCTAssertTrue(model.addTask(titled: "Other project task", in: otherTodo))
        let otherTasks = try model.store.tasks(projectId: otherProject.id)
        let otherCreated = try XCTUnwrap(otherTasks.first { $0.title == "Other project task" })
        XCTAssertTrue(otherCreated.labelIds.isEmpty)
        XCTAssertNil(otherCreated.moduleId)
    }
}
