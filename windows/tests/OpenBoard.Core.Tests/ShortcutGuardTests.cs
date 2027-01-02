using Xunit;

namespace OpenBoard.Core.Tests;

public class ShortcutGuardTests
{
    [Fact]
    public void SuppressesAltGrTextKeyEvenOutsideTextInput()
    {
        Assert.True(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            isTextKey: true,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: false));
    }

    [Fact]
    public void SuppressesCtrlAltTextKeyWhileTypingInTextInput()
    {
        Assert.True(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            isTextKey: true,
            isRightAltDown: false,
            isLeftAltDown: true,
            isTextInputFocused: true));
    }

    [Fact]
    public void AllowsPhysicalLeftCtrlLeftAltOutsideTextInput()
    {
        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            isTextKey: true,
            isRightAltDown: false,
            isLeftAltDown: true,
            isTextInputFocused: false));
    }

    [Fact]
    public void AllowsNavigationAndNonCtrlAltShortcuts()
    {
        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            isTextKey: false,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: true));

        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: false,
            isTextKey: true,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: true));
    }
}
