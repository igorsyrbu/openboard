import OpenBoardCore

/// A work item's comments: its conversation, oldest first. People and agents add them; only the app
/// deletes them. They aren't task History; a deleted one keeps a copy in the project's History.
extension AppModel {
    func comments(of task: TaskItem) -> [TaskComment] {
        _ = storeRevision
        return (try? store.comments(taskId: task.id)) ?? []
    }

    func commentDraft(for task: TaskItem) -> String {
        commentDrafts[task.id] ?? ""
    }

    func setCommentDraft(_ text: String, for task: TaskItem) {
        if text.isEmpty { commentDrafts[task.id] = nil } else { commentDrafts[task.id] = text }
    }

    /// Whether the draft has something to post (not only spaces and blank lines).
    func canPostComment(on task: TaskItem) -> Bool {
        !commentDraft(for: task).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    /// Posts the task's draft; on success the draft clears. A blank draft posts nothing.
    func postComment(on task: TaskItem) {
        guard canPostComment(on: task) else { return }
        guard attempt({ try store.addComment(taskId: task.id, body: commentDraft(for: task)) }) != nil else { return }
        commentDrafts[task.id] = nil
        commentsChanged()
    }

    func deleteComment(_ comment: TaskComment) {
        attempt { try store.deleteComment(id: comment.id) }
        commentsChanged()
    }

    /// Task › Add Comment… (⇧⌘M): the selected task's Comments tab, with the keyboard in its composer.
    func startComment(on task: TaskItem) {
        commentComposerTaskID = task.id
        commentComposerRequest &+= 1
    }

    /// Who wrote a comment: the app's own are "You"; agents and the command show their name.
    static func commentAuthor(_ comment: TaskComment) -> String {
        comment.author.isEmpty ? "You" : comment.author
    }
}
