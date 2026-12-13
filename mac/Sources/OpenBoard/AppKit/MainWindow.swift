import AppKit
import SwiftUI

// The main window's AppKit side: its traffic lights, and its frame saved without Resume.

/// Shows or hides the window's close, minimize, and zoom buttons.
struct WindowControls: NSViewRepresentable {
    let isHidden: Bool

    func makeNSView(context: Context) -> NSView {
        NSView()
    }

    func updateNSView(_ view: NSView, context: Context) {
        let hidden = isHidden
        DispatchQueue.main.async {
            for kind in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] {
                view.window?.standardWindowButton(kind)?.isHidden = hidden
            }
        }
    }
}

/// Keeps the window out of macOS's Resume: AppKit would otherwise photograph the whole window after
/// every state change to save with it (a 19 MB image plus a 19 MB copy each time, which left the app
/// 40 to 80 MB heavier after a while). The window's frame is saved by name instead.
struct MainWindowSetup: NSViewRepresentable {
    final class Probe: NSView {
        private var lights: TrafficLights?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            // Once per window. (SwiftUI may already have turned `isRestorable` off, so that can't tell.)
            guard let window, lights == nil else { return }
            window.isRestorable = false
            lights = TrafficLights(window: window)
            if !Launch.isTest {
                window.setFrameUsingName("Main")
                window.setFrameAutosaveName("Main")
            }
        }
    }

    func makeNSView(context: Context) -> Probe { Probe() }
    func updateNSView(_ view: Probe, context: Context) {}
}

/// Sets the close, minimize, and zoom buttons further in from the corner, where macOS's own apps with
/// a toolbar have them, instead of tight in a 28-point title bar. SwiftUI drops a real toolbar from a
/// window with a hidden title bar, so this moves the buttons itself, again whenever AppKit puts them
/// back (a resize, leaving full screen, a change of key window). Full screen keeps AppKit's layout.
@MainActor
final class TrafficLights {
    /// The close button's center, from the window's top left.
    static let center = CGPoint(x: 22, y: 24)
    /// From one button's center to the next.
    static let spacing = 22.0

    private weak var window: NSWindow?
    // Read in deinit to remove them; only touched on the main thread.
    nonisolated(unsafe) private var observers: [NSObjectProtocol] = []
    private var isPlacing = false
    private var appearance: NSKeyValueObservation?

    init(window: NSWindow) {
        self.window = window
        let center = NotificationCenter.default
        for name in [NSWindow.didResizeNotification, NSWindow.didExitFullScreenNotification,
                     NSWindow.didBecomeKeyNotification, NSWindow.didResignKeyNotification,
                     NSWindow.didBecomeMainNotification, NSWindow.didChangeScreenNotification] {
            observers.append(center.addObserver(forName: name, object: window, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.place() }
            })
        }
        // The buttons, and the title bar views around them: a change of light and dark mode (or an
        // inactive app) lays the title bar out again at its own 28-point height without moving the
        // buttons themselves, which left them pressed against the top edge.
        let close = window.standardWindowButton(.closeButton)
        let views = Self.kinds.compactMap { window.standardWindowButton($0) } + [close?.superview, close?.superview?.superview].compactMap { $0 }
        for view in views {
            view.postsFrameChangedNotifications = true
            observers.append(center.addObserver(forName: NSView.frameDidChangeNotification, object: view, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.place() }
            })
        }
        appearance = window.observe(\.effectiveAppearance) { [weak self] _, _ in
            DispatchQueue.main.async { MainActor.assumeIsolated { self?.place() } }
        }
        place()
    }

    deinit {
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
    }

    private static let kinds: [NSWindow.ButtonType] = [.closeButton, .miniaturizeButton, .zoomButton]

    func place() {
        guard !isPlacing, let window, !window.styleMask.contains(.fullScreen),
              let close = window.standardWindowButton(.closeButton),
              let bar = close.superview, let container = bar.superview
        else { return }
        isPlacing = true
        defer { isPlacing = false }
        // The title bar grows to hold the buttons at their new height, so they stay clickable.
        let height = Self.center.y * 2
        var frame = container.frame
        if frame.height != height {
            frame.size.height = height
            frame.origin.y = window.frame.height - height
            container.frame = frame
        }
        for (index, kind) in Self.kinds.enumerated() {
            guard let button = window.standardWindowButton(kind) else { continue }
            let size = button.frame.size
            let origin = CGPoint(
                x: Self.center.x + Self.spacing * Double(index) - size.width / 2,
                y: bar.isFlipped ? Self.center.y - size.height / 2 : bar.bounds.height - Self.center.y - size.height / 2
            )
            if button.frame.origin != origin { button.setFrameOrigin(origin) }
        }
    }
}
