#if TEST_TOOLS
import AppKit
import OpenBoardCore

/// Connectors in snapshot runs: installs the sample connectors (`APP_CONNECTOR_SAMPLES`, the repo's
/// `samples/connector`) in the /tmp store, sets one up for the first project and leaves the other
/// missing its secrets, so Settings, Project Settings, the bottom bar, and the task panel show them.
/// Logs `CONNECTORS` lines.
extension SnapshotRunner {
    static func setUpConnectors(model: AppModel, window: NSWindow, output: URL) async {
        guard let samples = ProcessInfo.processInfo.environment["APP_CONNECTOR_SAMPLES"] else {
            log("CONNECTORS skipped: no APP_CONNECTOR_SAMPLES")
            return
        }
        let folder = URL(fileURLWithPath: samples, isDirectory: true)
        guard let project = model.projects.first,
              let proposal = model.inspectConnector(at: folder.appending(path: "inbox")),
              let inbox = model.addConnector(at: folder.appending(path: "inbox")),
              let s3 = model.addConnector(at: folder.appending(path: "s3")) else {
            fail("CONNECTORS could not add the samples: \(model.errorMessage ?? "-")")
            return
        }
        log("CONNECTORS proposal \(proposal.id) permissions \(proposal.permissions.map(\.name).joined(separator: ","))")

        let file = URL(fileURLWithPath: NSTemporaryDirectory()).appending(path: "openboard-snap-inbox.txt")
        try? "".write(to: file, atomically: true, encoding: .utf8)
        let refusedPath = model.setConnectorValue(inbox, key: "file", json: "\"\(file.path)\"", projectID: project.id)
        let refusedLane = model.setConnectorValue(inbox, key: "lane", json: "\"nowhere\"", projectID: project.id)
        model.setConnectorEnabled(inbox, true, projectID: project.id)
        let chosen = model.connectorProject(inbox, projectID: project.id)
        log("CONNECTORS inbox on for \(project.key): \(chosen?.enabled == true), file saved \(refusedPath == nil), unknown lane refused \(refusedLane != nil)")
        if chosen?.enabled != true || refusedPath != nil { fail("CONNECTORS inbox project settings not saved") }

        // S3 can't be turned on while it lacks settings. Set up and on (aimed at a closed local port,
        // so a run never leaves the machine), then its passphrase removed: it needs a look.
        model.setConnectorEnabled(s3, true)
        let refusedOn = model.connector(withID: "s3")?.enabled == false
        model.errorMessage = nil
        for (key, value) in [("endpoint", "http://127.0.0.1:9"), ("bucket", "boards"), ("access_key", "snapshot"),
                             ("secret_key", "snapshot-secret"), ("passphrase", "snapshot-passphrase")] {
            _ = model.setConnectorValue(s3, key: key, json: "\"\(value)\"")
        }
        model.setConnectorEnabled(s3, true)
        _ = model.setConnectorValue(s3, key: "passphrase", json: nil)
        log("CONNECTORS s3 refused on while missing settings \(refusedOn)")
        if !refusedOn { fail("CONNECTORS s3 turned on without its settings") }
        let s3Now = model.connector(withID: "s3")
        log("CONNECTORS s3 attention '\(s3Now?.attention ?? "-")' secret saved \(s3Now?.value("secret_key")?.secretSaved == true) shown \(s3Now?.value("secret_key")?.valueJson ?? "nil")")
        if s3Now?.attention.isEmpty != false { fail("CONNECTORS s3 should need attention") }
        if s3Now?.value("secret_key")?.valueJson != nil { fail("CONNECTORS a secret's value reached the app") }

        // Project Settings, scrolled to the connector's section.
        model.projectBeingEdited = project
        try? await Task.sleep(for: .milliseconds(900))
        if let sheet = window.attachedSheet {
            for (mode, appearance) in modes {
                NSApp.appearance = NSAppearance(named: appearance)
                for scroll in views(in: sheet.contentView, of: NSScrollView.self) {
                    if let document = scroll.documentView {
                        let target = NSPoint(x: 0, y: max(0, document.frame.height * 0.55))
                        document.scroll(target)
                    }
                }
                try? await Task.sleep(for: .milliseconds(500))
                capture(sheet, to: output.appending(path: "project-connectors-\(mode).png"))
            }
        } else {
            fail("CONNECTORS no Project Settings sheet")
        }
        model.projectBeingEdited = nil
        try? await Task.sleep(for: .milliseconds(500))

        // A cron line of the person's own: refused when it runs more often than the manifest allows.
        let tooOften = model.setConnectorEvery(s3, "* * * * 1-5")
        let refusedBadLine = model.setConnectorEvery(s3, "0 25 * * *")
        let weekdays = model.setConnectorEvery(s3, "0 9 * * 1-5")
        let every = model.connector(withID: "s3")?.every ?? "-"
        log("CONNECTORS cron: every minute refused \(tooOften != nil && s3.fastestSeconds > 60 || tooOften == nil), bad hour refused '\(refusedBadLine ?? "-")', weekdays at 9 taken \(weekdays == nil) -> \(every)")
        if refusedBadLine == nil || weekdays != nil || every != "0 9 * * 1-5" { fail("CONNECTORS cron schedule not saved") }

        let found = SettingEntry.matching("bucket").contains { $0.id == SettingEntry.connectorID("s3", "bucket") }
        log("CONNECTORS settings search 'bucket' finds the s3 field \(found)")
        if !found { fail("CONNECTORS search misses connector fields") }

        // A link chip and a synced History entry on the first work item.
        if let task = model.tasks.first(where: { $0.projectId == project.id }) {
            _ = model.attempt {
                try model.store.connectTask(taskId: task.id, connector: "github", outsideId: "acme/web#24",
                                            url: "https://github.com/acme/web/issues/24")
            }
            model.reload()
            model.selectedTaskID = task.id
            try? await Task.sleep(for: .milliseconds(500))
            log("CONNECTORS links on \(task.id): \(model.outsideLinks(of: task).count)")
            for (mode, appearance) in modes {
                NSApp.appearance = NSAppearance(named: appearance)
                try? await Task.sleep(for: .milliseconds(500))
                capture(window, to: output.appending(path: "connector-links-\(mode).png"))
            }
            model.selectedTaskID = nil
        }
    }

    private static func fail(_ line: String) {
        failures += 1
        log("FAIL " + line)
    }
}
#endif
