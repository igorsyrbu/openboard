import AppKit
import OpenBoardCore
import SwiftUI

/// Connectors: adding and removing them, their settings, and running them. The rules live in the
/// core (`ConnectorHub`); questions that can take a while (Test Connection, a menu's options, an
/// action) run off the main thread.
extension AppModel {
    /// Connectors that need a look: a failed run or a missing setting.
    var connectorsNeedingAttention: [ConnectorInfo] {
        connectors.filter { !$0.attention.isEmpty }
    }

    func connector(withID id: String) -> ConnectorInfo? {
        connectors.first { $0.id == id }
    }

    /// What adding the connector in `folder` would do, to show before asking.
    func inspectConnector(at folder: URL) -> ConnectorProposal? {
        attempt { try connectorHub.inspect(folder: folder.path) }
    }

    @discardableResult
    func addConnector(at folder: URL) -> ConnectorInfo? {
        defer { reloadConnectors() }
        return attempt { try connectorHub.add(folder: folder.path) }
    }

    func removeConnector(_ connector: ConnectorInfo) {
        attempt { try connectorHub.remove(id: connector.id) }
        reloadConnectors()
    }

    /// Saves a setting at once, like the rest of Settings. `json` nil clears it. Returns whether it
    /// was taken; a refusal (a number out of range, a pattern) comes back as the message.
    @discardableResult
    func setConnectorValue(_ connector: ConnectorInfo, key: String, json: String?, projectID: String? = nil) -> String? {
        defer { reloadConnectors() }
        do {
            try connectorHub.setValue(id: connector.id, key: key, valueJson: json, projectId: projectID)
            return nil
        } catch {
            return error.userMessage
        }
    }

    func setConnectorEnabled(_ connector: ConnectorInfo, _ enabled: Bool, projectID: String? = nil) {
        attempt { try connectorHub.setEnabled(id: connector.id, enabled: enabled, projectId: projectID) }
        reloadConnectors()
    }

    /// A pace or a cron line of the person's own. Returns why it was refused, to show under it.
    @discardableResult
    func setConnectorEvery(_ connector: ConnectorInfo, _ every: String?) -> String? {
        defer { reloadConnectors() }
        do {
            try connectorHub.setEvery(id: connector.id, every: every)
            return nil
        } catch {
            return error.userMessage
        }
    }

    func connectorProject(_ connector: ConnectorInfo, projectID: String) -> ConnectorProjectInfo? {
        try? connectorHub.project(id: connector.id, projectId: projectID)
    }

    func runConnector(_ connector: ConnectorInfo) {
        attempt { try connectorHub.runNow(id: connector.id) }
        reloadConnectors()
    }

    func stopConnector(_ connector: ConnectorInfo) {
        connectorHub.stopRun(id: connector.id)
        reloadConnectors()
    }

    /// Runs every connector that's on, now.
    func runAllConnectors() {
        let ready = connectors.filter { ($0.enabled || !$0.projects.isEmpty) && $0.missing.isEmpty && !$0.running }
        for connector in ready {
            attempt { try connectorHub.runNow(id: connector.id) }
        }
        reloadConnectors()
    }

    func connectorLog(_ connector: ConnectorInfo) -> String {
        (try? connectorHub.log(id: connector.id)) ?? ""
    }

    /// Test Connection, off the main thread.
    func testConnector(_ connector: ConnectorInfo) async -> ConnectorAnswer {
        let hub = connectorHub, id = connector.id
        let result = await Task.detached { Result { try hub.check(id: id) } }.value
        let answer: ConnectorAnswer
        switch result {
        case .success(let answered): answer = answered
        case .failure(let error): answer = ConnectorAnswer(ok: false, message: error.userMessage, setting: "")
        }
        reloadConnectors()
        return answer
    }

    /// The choices of an `options_from` menu, off the main thread.
    func connectorOptions(_ connector: ConnectorInfo, name: String) async throws -> [ConnectorOption] {
        let hub = connectorHub, id = connector.id
        return try await Task.detached { try hub.options(id: id, name: name) }.value
    }

    /// One of its actions, with the chosen file or folder, off the main thread.
    func runConnectorAction(_ connector: ConnectorInfo, action: ConnectorActionInfo, input: URL?) async -> ConnectorAnswer {
        let hub = connectorHub, id = connector.id, actionID = action.id, path = input?.path
        let result = await Task.detached { Result { try hub.runAction(id: id, action: actionID, input: path) } }.value
        let answer: ConnectorAnswer
        switch result {
        case .success(let answered): answer = answered
        case .failure(let error): answer = ConnectorAnswer(ok: false, message: error.userMessage, setting: "")
        }
        reloadConnectors()
        return answer
    }

    /// Opens Settings on the Connectors pane.
    func showConnectors() {
        defaults.set(SettingsTab.connectors.rawValue, forKey: SettingKey.settingsTab)
        revealedSetting = SettingEntry.paneID(.connectors)
        // The app menu's Settings… item; SwiftUI offers no call to open the window from a model.
        let item = NSApp.mainMenu?.items.first?.submenu?.items.first { $0.keyEquivalent == "," }
        if let item, let action = item.action {
            NSApp.sendAction(action, to: item.target, from: item)
        }
    }

    // MARK: Outside links and History

    func outsideLinks(of task: TaskItem) -> [OutsideLink] {
        _ = storeRevision
        return (try? store.outsideLinks(taskId: task.id, connector: nil)) ?? []
    }

    /// Sets back what a History entry set, as a new edit every device takes.
    func restore(_ change: TaskChange) {
        attempt { try store.restoreChange(change: "t\(change.seq)") }
        reload()
    }
}

extension ConnectorInfo {
    /// What the row says under the name: running now, why it needs a look, or how the last run went.
    var summary: String {
        if running { return liveStatus.isEmpty ? "Running…" : liveStatus }
        if !attention.isEmpty { return attention }
        guard let run = lastRun else { return enabled || !projects.isEmpty ? "Not run yet" : "Off" }
        let when = Date(timeIntervalSince1970: Double(run.endedAt) / 1000).formatted(.relative(presentation: .named))
        return run.status.isEmpty ? "Ran \(when)" : "\(run.status) · \(when)"
    }

    var modeTitle: String {
        switch mode {
        case "schedule": every.isEmpty ? "On a schedule" : (every.contains(" ") || every.hasPrefix("@") ? "At \(every)" : "Every \(every)")
        case "always": "Always running"
        case "on-change": "When the board changes"
        default: "When you run it"
        }
    }

    func value(_ key: String) -> ConnectorValue? {
        values.first { $0.key == key }
    }
}
