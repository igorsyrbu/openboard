import OpenBoardCore
import SwiftUI

/// A project's archived work items, most recently archived first. Restore puts one back in the lane it
/// left; delete removes it for good.
struct ArchivedTasksView: View {
    let model: AppModel
    let project: Project
    @ViewState private var tasks: [TaskItem] = []
    @ViewState private var pendingDeletion: TaskItem?
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                ProjectTile(icon: project.icon, size: 20)
                Text("Archived in \(project.name)").font(.headline)
                Spacer()
            }
            .padding(14)
            Divider()
            if tasks.isEmpty {
                ContentUnavailableView("Nothing Archived", systemImage: "archivebox",
                                       description: Text("Archive a work item from its menu. It waits here until you restore it."))
            } else {
                List(tasks, id: \.id) { task in
                    HStack(spacing: 10) {
                        KindIcon(kind: task.kind)
                        Text(model.identifier(of: task))
                            .font(.system(size: 12, weight: .medium).monospacedDigit())
                            .foregroundStyle(.secondary)
                        Text(task.title).lineLimit(1)
                        Spacer(minLength: 8)
                        if let archivedAt = task.archivedAt {
                            Text(Date(timeIntervalSince1970: Double(archivedAt) / 1000), format: .relative(presentation: .named))
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Button("Restore") {
                            model.restoreTask(task)
                            reload()
                        }
                        .glassButton()
                        .controlSize(.small)
                        Button {
                            pendingDeletion = task
                        } label: {
                            Image(systemName: "trash")
                        }
                        .glassButton(circle: true)
                        .controlSize(.small)
                        .help("Delete for good…")
                    }
                    .padding(.vertical, 2)
                }
                .listStyle(.inset(alternatesRowBackgrounds: false))
            }
            HStack {
                Text("Agents archive instead of deleting, so nothing is lost by accident.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding(14)
        }
        .frame(width: 520, height: 420)
        .onAppear(perform: reload)
        .onChange(of: model.tasks) { reload() }
        .confirmationDialog(
            "Delete “\(pendingDeletion?.title ?? "")”?",
            isPresented: Binding(get: { pendingDeletion != nil }, set: { if !$0 { pendingDeletion = nil } }),
            presenting: pendingDeletion
        ) { task in
            Button("Delete Task", role: .destructive) {
                model.deleteTask(task)
                reload()
            }
        } message: { _ in
            Text("You can’t undo this.")
        }
    }

    private func reload() {
        tasks = model.archivedTasks(forProject: project.id)
    }
}
