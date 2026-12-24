import OpenBoardCore
import SwiftUI

/// The project menu, the same wherever a project is right-clicked: its page title, its empty sidebar
/// space, or its icon in the bottom bar. The Project menu in the menu bar has the same items, and
/// `SidebarMenuFallback` shows a subset when SwiftUI's menu doesn't come up.
struct ProjectMenu: View {
    let model: AppModel
    let project: Project

    /// One entry of the menu; `nil` stands for a divider.
    struct Item {
        let title: String
        var isDestructive = false
        let action: () -> Void
    }

    static func items(model: AppModel, project: Project, forFallback: Bool = false) -> [Item?] {
        let common: [Item?] = [
            Item(title: "Change Icon…") { model.changeIcon(of: project) },
            Item(title: "Rename") { model.beginRename(project) },
            Item(title: "Edit Theme…") { model.editTheme(of: project) },
            Item(title: "Project Settings…") { model.projectBeingEdited = project },
            nil,
            Item(title: "New Module…") { model.newModule(in: project) },
            nil,
            Item(title: "Export Project…") { DataTransfer.exportProject(project, from: model) },
            Item(title: "Archived Work Items…") { model.archiveProjectID = project.id },
            Item(title: "Manage Projects…") { model.isManagingProjects = true },
        ]
        // The fallback can't tell a click on a label from one on the project.
        if forFallback { return common }
        return common + [
            nil,
            Item(title: "Archive Project") { model.archiveProject(project) },
            Item(title: "Delete Project…", isDestructive: true) { model.projectPendingDeletion = project },
        ]
    }

    var body: some View {
        ForEach(Array(Self.items(model: model, project: project).enumerated()), id: \.offset) { _, item in
            if let item {
                Button(item.title, role: item.isDestructive ? .destructive : nil, action: item.action)
            } else {
                Divider()
            }
        }
    }
}
