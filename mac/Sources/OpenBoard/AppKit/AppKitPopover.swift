import AppKit
import SwiftUI

extension View {
    /// Like SwiftUI's `popover(isPresented:arrowEdge:content:)`, but an AppKit `NSPopover` that lets go of
    /// its content when it closes. SwiftUI's keeps every popover it ever showed alive (window, views, and
    /// state, 1 to 3 MB each), so opening one again and again slowly filled memory.
    func appKitPopover(
        isPresented: Binding<Bool>, arrowEdge: Edge = .top, @ViewBuilder content: @escaping () -> some View
    ) -> some View {
        background(PopoverAnchor(isPresented: isPresented, edge: arrowEdge, content: content))
    }
}

private struct PopoverAnchor<Content: View>: NSViewRepresentable {
    @Binding var isPresented: Bool
    let edge: Edge
    let content: () -> Content

    func makeCoordinator() -> PopoverCoordinator { PopoverCoordinator() }

    func makeNSView(context: Context) -> NSView { NSView() }

    func updateNSView(_ view: NSView, context: Context) {
        let coordinator = context.coordinator
        coordinator.close = { isPresented = false }
        if isPresented {
            if let hosting = coordinator.popover?.contentViewController as? NSHostingController<AnyView> {
                hosting.rootView = root
            } else {
                // Once the anchor is laid out and in the window.
                DispatchQueue.main.async { coordinator.show(root, from: view, edge: edge.rectEdge) }
            }
        } else {
            coordinator.popover?.close()
        }
    }

    static func dismantleNSView(_ view: NSView, coordinator: PopoverCoordinator) {
        coordinator.popover?.close()
    }

    /// The popover's content with what the main window's content gets from the app.
    private var root: AnyView {
        AnyView(content().modifier(Themed()).defaultAppStorage(Launch.defaults))
    }
}

/// Owns the open popover for `PopoverAnchor`. Kept outside the generic view: nested in it, Swift 6.3's
/// optimizer crashed on its deinit (signal 11 in EarlyPerfInliner), which broke the release build.
private final class PopoverCoordinator: NSObject, NSPopoverDelegate {
    var popover: NSPopover?
    var close: () -> Void = {}

    func show(_ root: AnyView, from view: NSView, edge: NSRectEdge) {
        guard popover == nil, view.window != nil else { return }
        let popover = NSPopover()
        popover.behavior = .transient
        popover.animates = true
        popover.delegate = self
        let hosting = NSHostingController(rootView: root)
        hosting.sizingOptions = .preferredContentSize
        popover.contentViewController = hosting
        self.popover = popover
        popover.show(relativeTo: view.bounds, of: view, preferredEdge: edge)
    }

    func popoverDidClose(_ notification: Notification) {
        popover?.contentViewController = nil
        popover?.delegate = nil
        popover = nil
        close()
    }
}

private extension Edge {
    /// The anchor's side the popover opens on (AppKit views count y from the bottom).
    var rectEdge: NSRectEdge {
        switch self {
        case .top: .maxY
        case .bottom: .minY
        case .leading: .minX
        case .trailing: .maxX
        }
    }
}
