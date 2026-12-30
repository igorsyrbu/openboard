import OpenBoardCore
import XCTest
@testable import OpenBoard

/// Manage Labels…, Add Labels, and Edit Labels open Project Settings at the labels.
@MainActor final class ManageLabelsTests: XCTestCase {
    func testOnlyManageLabelsOpensSettingsAtLabels() throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Label Test")
        let suite = "OpenBoard-tests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        addTeardownBlock { UserDefaults.standard.removePersistentDomain(forName: suite) }
        let model = AppModel(store: store, storePath: ":memory:", defaults: defaults)

        model.manageLabels(of: project)
        XCTAssertEqual(model.projectBeingEdited?.id, project.id)
        XCTAssertTrue(model.projectSettingsShowLabels)

        model.projectBeingEdited = nil
        model.projectBeingEdited = project
        XCTAssertFalse(model.projectSettingsShowLabels)
    }
}
