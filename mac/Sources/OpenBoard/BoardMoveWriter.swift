import OpenBoardCore

enum BoardSwimlaneChange: Equatable, @unchecked Sendable {
    case module(String?)
    case priority(Priority)
    case label(from: String?, to: String?)
}

nonisolated struct BoardMoveResult: Sendable {
    let task: TaskItem
    /// Active destination order read after the commit (archived rows can occupy stored ranks).
    /// A failed follow-up read must not turn a successful commit into a rejected move.
    let destination: [TaskItem]?
    var swimlaneChange: BoardSwimlaneChange? = nil
}

/// Board drops cross this boundary before entering synchronous Rust/SQLite code.
/// The actor serializes writes; a task cancellation never pretends a committed write was undone.
actor BoardMoveWriter {
    private let operation: @Sendable (String, String, Int, BoardSwimlaneChange?) -> Result<BoardMoveResult, Error>

    init(store: ProjectStore) {
        operation = { taskID, laneID, index, swimlaneChange in
            Result {
                var task = try store.moveTask(id: taskID, laneId: laneID, index: UInt32(max(index, 0)))
                if let swimlaneChange {
                    switch swimlaneChange {
                    case .module(let moduleID):
                        if task.moduleId != moduleID {
                            var edited = task
                            edited.moduleId = moduleID
                            task = try store.updateTaskFrom(base: task, edited: edited)
                        }
                    case .priority(let priority):
                        if task.priority != priority {
                            var edited = task
                            edited.priority = priority
                            task = try store.updateTaskFrom(base: task, edited: edited)
                        }
                    case .label(let fromID, let toID):
                        var ids = Set(task.labelIds)
                        if let toID {
                            if let fromID { ids.remove(fromID) }
                            ids.insert(toID)
                        } else {
                            ids.removeAll()
                        }
                        if ids != Set(task.labelIds) {
                            task = try store.setTaskLabels(taskId: task.id, labelIds: Array(ids))
                        }
                    }
                }
                let destination = try? store.tasks(projectId: task.projectId).filter { $0.laneId == laneID }
                return BoardMoveResult(task: task, destination: destination, swimlaneChange: swimlaneChange)
            }
        }
    }

    init(operation: @escaping @Sendable (String, String, Int) -> Result<BoardMoveResult, Error>) {
        self.operation = { taskID, laneID, index, _ in
            operation(taskID, laneID, index)
        }
    }

    func move(_ taskID: String, to laneID: String, at index: Int, swimlaneChange: BoardSwimlaneChange? = nil) -> Result<BoardMoveResult, Error> {
        operation(taskID, laneID, index, swimlaneChange)
    }
}
