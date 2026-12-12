import AppKit
import SwiftUI

/// Draws the chosen icon, in the chosen look (Settings › Icon), in the Dock while the app runs, and writes
/// it onto the app bundle so Finder, Launchpad, and the Dock after quitting show it too. The look is the
/// user's choice, not the system's light or dark mode.
enum DockIcon {
    private static var shown: (style: AppIconStyle, look: AppIconLook)?
    private static var observers: [NSObjectProtocol] = []
    private static var pendingBundleIcon: DispatchWorkItem?

    private static var defaults = UserDefaults.standard

    static func follow(_ defaults: UserDefaults) {
        Self.defaults = defaults
        refresh()
        observers = [
            NotificationCenter.default.addObserver(
                forName: UserDefaults.didChangeNotification, object: defaults, queue: .main
            ) { _ in MainActor.assumeIsolated { refresh() } },
        ]
    }

    /// Writes a choice still waiting for its pause, so it isn't lost when the app quits right after it.
    static func flush() {
        guard let pending = pendingBundleIcon else { return }
        pending.cancel()
        pendingBundleIcon = nil
        if let shown { BundleIcon.write(shown.style, look: shown.look) }
    }

    private static func refresh() {
        apply(defaults.choice(SettingKey.appIcon, default: AppIconStyle.standard),
              look: defaults.choice(SettingKey.appIconLook, default: AppIconLook.light))
    }

    /// Always drawn by the app, even when it matches the bundle's icon, so the Dock shows it exactly as
    /// drawn and never in macOS 26's gray box.
    private static func apply(_ style: AppIconStyle, look: AppIconLook) {
        guard shown?.style != style || shown?.look != look else { return }
        shown = (style, look)
        NSApp.applicationIconImage = render(AppIconCanvas(style: style, isDark: look.isDark), side: 128)
        scheduleBundleIcon(style, look: look)
    }

    /// The bundle icon waits for a short pause: clicking through the styles writes only the last one.
    private static func scheduleBundleIcon(_ style: AppIconStyle, look: AppIconLook) {
        guard BundleIcon.isEnabled else { return }
        pendingBundleIcon?.cancel()
        let work = DispatchWorkItem {
            pendingBundleIcon = nil
            BundleIcon.write(style, look: look)
        }
        pendingBundleIcon = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4, execute: work)
    }

    /// `side` points at 2x: 128 covers the largest Dock icon (magnified, the Dock tops out at 128 points)
    /// and the app switcher. SwiftUI renders in extended range (8 bytes a pixel); copying into an 8-bit
    /// sRGB context keeps the image small (256 KB at 128) and in full color, which macOS 26 needs to keep
    /// an icon out of its gray box.
    static func render(_ icon: some View, side: Int) -> NSImage? {
        let pixels = side * 2
        return autoreleasepool {
            let renderer = ImageRenderer(content: icon.frame(width: CGFloat(side), height: CGFloat(side)))
            renderer.scale = 2
            guard let rendered = renderer.cgImage,
                  let space = CGColorSpace(name: CGColorSpace.sRGB),
                  let context = CGContext(
                      data: nil, width: pixels, height: pixels, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
                  )
            else { return nil }
            context.draw(rendered, in: CGRect(x: 0, y: 0, width: pixels, height: pixels))
            return context.makeImage().map { NSImage(cgImage: $0, size: NSSize(width: side, height: side)) }
        }
    }
}

/// The chosen icon written onto the app bundle as a custom icon (`NSWorkspace.setIcon`), which is what
/// macOS shows while the app isn't running. A choice that matches the .icns build.sh baked in
/// (`OAIconStyle`, `OAIconLook`) removes the custom icon instead. An extended attribute on the bundle
/// records which icon was written, so a launch writes nothing when it is already there; build.sh makes a
/// new bundle, which starts without one.
private enum BundleIcon {
    private static let marker = "com.igorsyrbu.openboard.icon"

    /// Test runs (a store in /tmp) start the installed app, so they leave its bundle alone unless
    /// `APP_BUNDLE_ICON=1` asks for it (on a copy).
    static var isEnabled: Bool {
        !Launch.isTest || ProcessInfo.processInfo.environment["APP_BUNDLE_ICON"] == "1"
    }

    static func write(_ style: AppIconStyle, look: AppIconLook) {
        let bundle = Bundle.main
        guard bundle.bundleURL.pathExtension == "app" else { return }
        let path = bundle.bundlePath
        let wanted = "\(style.rawValue)/\(look.rawValue)"
        let baked = bundle.object(forInfoDictionaryKey: "OAIconStyle") as? String == style.rawValue
            && bundle.object(forInfoDictionaryKey: "OAIconLook") as? String == look.rawValue
        let written = readMarker(path)
        if baked {
            guard written != nil else { return }
            if NSWorkspace.shared.setIcon(nil, forFile: path, options: []) { removexattr(path, marker, 0) }
        } else {
            guard written != wanted,
                  let image = DockIcon.render(AppIconBundleArt(style: style, isDark: look.isDark), side: 512)
            else { return }
            // Fails quietly when the app sits where the user can't write (an admin's /Applications): the Dock
            // still shows the choice while the app runs.
            if NSWorkspace.shared.setIcon(image, forFile: path, options: []) {
                setxattr(path, marker, wanted, wanted.utf8.count, 0, 0)
            }
        }
    }

    private static func readMarker(_ path: String) -> String? {
        let size = getxattr(path, marker, nil, 0, 0, 0)
        guard size > 0 else { return nil }
        var bytes = [UInt8](repeating: 0, count: size)
        guard getxattr(path, marker, &bytes, size, 0, 0) == size else { return nil }
        return String(decoding: bytes, as: UTF8.self)
    }
}
