namespace OpenBoard.Core;

/// Prevents Windows Ctrl+Alt shortcuts from stealing AltGr diacritic input.
public static class ShortcutGuard
{
    /// Returns true when the virtual key can produce a text character under AltGr (including Space and OEM keys).
    public static bool IsAltGrTextKey(int virtualKey)
    {
        return virtualKey is 0x20 // Space (inserts NBSP on several AltGr layouts)
            or (>= 0x30 and <= 0x39) // 0..9
            or (>= 0x41 and <= 0x5A) // A..Z
            or (>= 186 and <= 192) // OEM punctuation (; = , - . / `)
            or (>= 219 and <= 222) // OEM brackets/backslash/quote ([ \ ] ')
            or 226; // OEM_102 (< > | on ISO keyboards)
    }

    /// Returns true when a ToUnicodeEx result represents a dead key or printable character.
    public static bool ProducesPrintableCharacter(int toUnicodeResult, char firstChar)
    {
        return toUnicodeResult < 0 || (toUnicodeResult > 0 && !char.IsControl(firstChar));
    }

    /// Returns true when a Ctrl+Alt shortcut should be skipped so Windows can translate the key as text.
    /// Windows synthesizes LeftCtrl+RightAlt for AltGr, and on layouts where Ctrl+Alt maps to characters
    /// physical Ctrl+Alt also produces localized glyphs inside text controls.
    public static bool ShouldIgnoreForAltGr(
        bool isCtrlAltOnly,
        int virtualKey,
        bool layoutProducesCharacter,
        bool isRightAltDown,
        bool isLeftAltDown,
        bool isTextInputFocused)
    {
        if (!isCtrlAltOnly || !IsAltGrTextKey(virtualKey) || !layoutProducesCharacter) return false;
        if (isRightAltDown && !isLeftAltDown) return true;
        return isTextInputFocused;
    }
}
