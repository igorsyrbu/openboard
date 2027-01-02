namespace OpenBoard.Core;

/// Prevents Windows Ctrl+Alt shortcuts from stealing AltGr diacritic input.
public static class ShortcutGuard
{
    /// Returns true when a Ctrl+Alt shortcut should be skipped so Windows can translate the key as text.
    /// Windows synthesizes LeftCtrl+RightAlt for AltGr, and on AltGr keyboard layouts physical Ctrl+Alt
    /// also produces localized characters inside text controls.
    public static bool ShouldIgnoreForAltGr(
        bool isCtrlAltOnly,
        bool isTextKey,
        bool isRightAltDown,
        bool isLeftAltDown,
        bool isTextInputFocused)
    {
        if (!isCtrlAltOnly || !isTextKey) return false;
        if (isRightAltDown && !isLeftAltDown) return true;
        return isTextInputFocused;
    }
}
