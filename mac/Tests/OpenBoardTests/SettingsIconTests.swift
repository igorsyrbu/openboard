import OpenBoardCore
import XCTest
@testable import OpenBoard

/// The icon popover in Project Settings is one of the things open over the window, but inside that sheet.
@MainActor final class SettingsIconTests: XCTestCase {
    func testIconPopoverKeepsItsSheetAndClosesWithTheRest() throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Icon Test")
        let suite = "OpenBoard-tests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        addTeardownBlock { UserDefaults.standard.removePersistentDomain(forName: suite) }
        let model = AppModel(store: store, storePath: ":memory:", defaults: defaults)

        model.projectBeingEdited = project
        model.isPickingSettingsIcon = true
        XCTAssertEqual(model.projectBeingEdited?.id, project.id)

        // Something else opens: the popover and its sheet both close.
        model.isSearching = true
        XCTAssertFalse(model.isPickingSettingsIcon)
        XCTAssertNil(model.projectBeingEdited)

        // The sheet opens without the popover, also when that was left open.
        model.isPickingSettingsIcon = true
        XCTAssertFalse(model.isSearching)
        model.projectBeingEdited = project
        XCTAssertFalse(model.isPickingSettingsIcon)
    }
}
