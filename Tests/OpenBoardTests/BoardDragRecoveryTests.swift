import AppKit
import OpenBoardCore
import XCTest
@testable import OpenBoard

final class BoardDragRecoveryTests: XCTestCase {
    @MainActor func testMissingPlaceholderCannotParkDropForever() async throws {
        try await checkRecovery(.missing)
    }

    @MainActor func testDisappearingLaneCancelsPendingDrop() async throws {
        try await checkRecovery(.removed)
    }

    @MainActor func testDetachInvalidatesDelayedRecovery() async throws {
        try await checkRecovery(.detached)
    }

    @MainActor func testMeasurementResumesBeforeRecoveryDeadline() async throws {
        try await checkRecovery(.measured)
    }

    @MainActor func testMissingSwimlanePlaceholderUsesCellGeometry() async throws {
        try await checkRecovery(.missing, grouped: true)
    }

    @MainActor func testOnlyMatchingSwimlaneResumesPendingDrop() async throws {
        try await checkRecovery(.measured, grouped: true)
    }

    private enum Scenario { case missing, removed, detached, measured }

    @MainActor private func checkRecovery(_ scenario: Scenario, grouped: Bool = false) async throws {
        _ = NSApplication.shared
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Drop recovery")
        let lanes = try store.lanes(projectId: project.id)
        let source = try XCTUnwrap(lanes.first { $0.status == .todo })
        let target = try XCTUnwrap(lanes.first { $0.status == .doing })
        let task = try store.createTask(laneId: source.id, title: "Recover", atTop: false)
        let suite = "OpenBoard-recovery-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let model = AppModel(store: store, storePath: ":memory:", defaults: defaults)
        model.destination = .project(project.id)
        let drag = model.boardDrag
        let frame = CGRect(x: 10, y: 20, width: 240, height: 80)
        let viewport = CGRect(x: 270, y: 20, width: 260, height: 500)
        drag.geometry.measureCard(task.id, owner: UUID(), frame: frame)
        let destination = DropTarget(laneID: target.id, slot: 0, swimlaneKey: grouped ? "module:none" : nil)
        let key = destination.targetKey
        if let row = destination.swimlaneKey {
            drag.geometry.cellMeta[key] = (target.id, row)
        }
        drag.geometry.viewports[key] = viewport
        drag.geometry.lanes[key] = viewport
        drag.geometry.orders[key] = BoardDropLayout()
        drag.update(task, location: CGPoint(x: 300, y: 80), start: CGPoint(x: 30, y: 40), model: model)
        XCTAssertEqual(model.dragging?.target, destination)
        drag.end(task, model: model)
        XCTAssertNil(drag.pointer.landing)
        switch scenario {
        case .missing: break
        case .removed: drag.removedLane(key, model: model)
        case .detached: drag.detach(model: model)
        case .measured:
            if grouped {
                let sibling = DropTarget(laneID: target.id, slot: 0, swimlaneKey: "module:other").targetKey
                let unrelated = UUID()
                drag.geometry.registerPlaceholder(laneID: sibling, slot: 0, owner: unrelated)
                drag.measuredPlaceholder(frame, laneID: sibling, slot: 0, owner: unrelated, model: model)
                XCTAssertNil(drag.pointer.landing)
            }
            let owner = UUID()
            drag.geometry.registerPlaceholder(laneID: key, slot: 0, owner: owner)
            drag.measuredPlaceholder(CGRect(x: 278, y: 20, width: 240, height: 80),
                                     laneID: key, slot: 0, owner: owner, model: model)
            XCTAssertNotNil(drag.pointer.landing)
        }
        try await Task.sleep(for: .milliseconds(250))
        // With no SwiftUI tree the animation need not complete, but waiting for geometry must end.
        XCTAssertTrue(drag.pointer.landing != nil || drag.pointer.task == nil,
                      "drop is still waiting for a geometry callback that will never arrive")
        let saved = try XCTUnwrap(store.tasks(projectId: project.id).first { $0.id == task.id })
        XCTAssertEqual(saved.laneId, scenario == .missing || scenario == .measured ? target.id : source.id)
        if scenario == .detached { XCTAssertNil(model.dragging) }
        drag.detach(model: model)
    }
}
