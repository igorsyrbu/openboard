import SwiftUI

/// On this SDK `@State` resolves to a macro whose plugin (SwiftUIMacros) ships only with Xcode,
/// not with the Command Line Tools. A type alias reaches SwiftUI's `State` property wrapper
/// directly, so the app builds without Xcode. Use `@ViewState` wherever `@State` would go.
typealias ViewState<Value> = SwiftUI.State<Value>
