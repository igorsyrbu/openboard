import AppKit
import OpenBoardCore
import SwiftUI

/// One setting of a connector, drawn from its manifest field: the control its type asks for, its
/// help, and an error under it. Every change saves at once; the core checks the value.
struct ConnectorFieldRow: View {
    let model: AppModel
    let connector: ConnectorInfo
    let field: ConnectorField
    /// The project these settings are for, or nil for the connector's own.
    let projectID: String?
    let value: ConnectorValue?
    let error: String?
    @ViewState private var refused: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            control
            if let message = refused ?? error {
                Label(message, systemImage: "exclamationmark.circle.fill")
                    .font(.caption)
                    .foregroundStyle(.red)
            } else if !field.help.isEmpty {
                Text(field.help)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var label: String {
        field.label
    }

    @ViewBuilder
    private var control: some View {
        switch field.kind {
        case "secret":
            SecretField(label: label, isSaved: value?.secretSaved ?? false, save: save)
        case "toggle":
            Toggle(label, isOn: Binding(
                get: { (current as? Bool) ?? false },
                set: { save($0 ? "true" : "false") }
            ))
        case "choice":
            ChoiceField(model: model, connector: connector, field: field, selection: currentText, save: saveText)
        case "project":
            Picker(label, selection: Binding(get: { currentText }, set: { saveText($0) })) {
                Text("None").tag("")
                ForEach(model.projects, id: \.id) { Text($0.name).tag($0.key) }
            }
        case "lane", "label", "module":
            if let projectID {
                Picker(label, selection: Binding(get: { currentText }, set: { saveText($0) })) {
                    Text("None").tag("")
                    ForEach(names(in: projectID), id: \.self) { Text($0).tag($0) }
                    if !currentText.isEmpty, !names(in: projectID).contains(currentText) {
                        Text(currentText).tag(currentText)
                    }
                }
            } else {
                TextSettingField(label: label, prompt: field.placeholder, text: currentText, save: saveText)
            }
        case "folder", "file":
            PathField(label: label, path: currentText, isFolder: field.kind == "folder", save: saveText)
        case "list":
            TextSettingField(label: label, prompt: field.placeholder.isEmpty ? "One per line" : field.placeholder,
                             text: ((current as? [Any]) ?? []).compactMap { $0 as? String }.joined(separator: "\n"),
                             lines: true) { text in
                let lines = text.split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                save(lines.isEmpty ? nil : json(lines))
            }
        case "mapping":
            MappingField(label: label, mapping: (current as? [String: Any])?.compactMapValues { $0 as? String } ?? [:]) {
                save($0.isEmpty ? nil : json($0))
            }
        case "number":
            TextSettingField(label: label, prompt: field.placeholder, text: currentText) { text in
                let trimmed = text.trimmingCharacters(in: .whitespaces)
                save(trimmed.isEmpty ? nil : (Double(trimmed) != nil ? trimmed : json(trimmed)))
            }
        default:
            TextSettingField(label: label, prompt: field.placeholder, text: currentText, save: saveText)
        }
    }

    /// The saved value, or the field's default.
    private var current: Any? {
        let text = value?.valueJson ?? field.defaultJson
        guard let data = text?.data(using: .utf8) else { return nil }
        return try? JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed])
    }

    private var currentText: String {
        switch current {
        case let text as String: text
        case let number as NSNumber: number.stringValue
        default: ""
        }
    }

    private func names(in projectID: String) -> [String] {
        switch field.kind {
        case "lane": model.lanes(forProject: projectID).map(\.name)
        case "label": model.labels(forProject: projectID).map(\.name)
        default: model.modules(forProject: projectID).map(\.name)
        }
    }

    private func saveText(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        save(trimmed.isEmpty ? nil : json(trimmed))
    }

    private func save(_ json: String?) {
        refused = model.setConnectorValue(connector, key: field.key, json: json, projectID: projectID)
    }

    private func json(_ value: Any) -> String {
        let data = try? JSONSerialization.data(withJSONObject: value, options: [.fragmentsAllowed, .sortedKeys])
        return data.flatMap { String(data: $0, encoding: .utf8) } ?? "null"
    }
}

/// Text that saves on Return or when the field loses focus, not on every keystroke.
private struct TextSettingField: View {
    let label: String
    let prompt: String
    let text: String
    var lines = false
    let save: (String) -> Void
    @ViewState private var draft: String?
    @FocusState private var isFocused: Bool

    var body: some View {
        TextField(label, text: Binding(get: { draft ?? text }, set: { draft = $0 }),
                  prompt: prompt.isEmpty ? nil : Text(prompt), axis: lines ? .vertical : .horizontal)
            .lineLimit(lines ? 2...6 : 1...1)
            .focused($isFocused)
            .onSubmit(commit)
            .onChange(of: isFocused) { if !isFocused { commit() } }
    }

    private func commit() {
        guard let draft, draft != text else { return }
        save(draft)
        self.draft = nil
    }
}

/// A secret: never shown again once saved, only "Saved" with Replace and Remove.
private struct SecretField: View {
    let label: String
    let isSaved: Bool
    let save: (String?) -> Void
    @ViewState private var isReplacing = false
    @ViewState private var draft = ""

    var body: some View {
        if isSaved && !isReplacing {
            LabeledContent(label) {
                HStack(spacing: 8) {
                    Label("Saved", systemImage: "lock.fill")
                        .foregroundStyle(.secondary)
                    Button("Replace…") { isReplacing = true }
                    Button("Remove") { save(nil) }
                }
            }
        } else {
            LabeledContent(label) {
                HStack(spacing: 8) {
                    SecureField(label, text: $draft, prompt: Text(isSaved ? "New value" : "Not saved"))
                        .labelsHidden()
                        .onSubmit(commit)
                    Button("Save", action: commit)
                        .disabled(draft.isEmpty)
                    if isReplacing {
                        Button("Cancel") {
                            draft = ""
                            isReplacing = false
                        }
                    }
                }
            }
        }
    }

    private func commit() {
        guard !draft.isEmpty else { return }
        let data = try? JSONSerialization.data(withJSONObject: draft, options: [.fragmentsAllowed])
        save(data.flatMap { String(data: $0, encoding: .utf8) })
        draft = ""
        isReplacing = false
    }
}

/// A menu of the field's options, or of options the connector looks up (`options_from`), loaded
/// when asked, since that runs the program.
private struct ChoiceField: View {
    let model: AppModel
    let connector: ConnectorInfo
    let field: ConnectorField
    let selection: String
    let save: (String) -> Void
    @ViewState private var loaded: [ConnectorOption]?
    @ViewState private var isLoading = false
    @ViewState private var loadError: String?

    private var options: [ConnectorOption] {
        if field.optionsFrom.isEmpty { return field.options.map { ConnectorOption(value: $0, label: $0) } }
        var options = loaded ?? []
        if !selection.isEmpty, !options.contains(where: { $0.value == selection }) {
            options.insert(ConnectorOption(value: selection, label: selection), at: 0)
        }
        return options
    }

    var body: some View {
        HStack {
            Picker(field.label, selection: Binding(get: { selection }, set: { save($0) })) {
                if !field.required || selection.isEmpty { Text("None").tag("") }
                ForEach(options, id: \.value) { Text($0.label).tag($0.value) }
            }
            if !field.optionsFrom.isEmpty {
                Button {
                    load()
                } label: {
                    if isLoading { ProgressView().controlSize(.small) } else { Image(systemName: "arrow.clockwise") }
                }
                .help(loaded == nil ? "Load the choices" : "Load the choices again")
                .disabled(isLoading)
            }
        }
        if let loadError {
            Text(loadError)
                .font(.caption)
                .foregroundStyle(.red)
        }
    }

    private func load() {
        Task {
            isLoading = true
            do {
                loaded = try await model.connectorOptions(connector, name: field.optionsFrom)
                loadError = nil
            } catch {
                loadError = error.userMessage
            }
            isLoading = false
        }
    }
}
