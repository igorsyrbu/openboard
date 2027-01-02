using Xunit;

namespace OpenBoard.Core.Tests;

public class ShortcutGuardTests
{
    private const int VkE = 0x45;
    private const int VkSpace = 0x20;
    private const int VkLeft = 0x25;

    [Fact]
    public void SuppressesAltGrTextKeyEvenOutsideTextInput()
    {
        Assert.True(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkE,
            layoutProducesCharacter: true,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: false));
    }

    [Fact]
    public void SuppressesCtrlAltTextKeyWhileTypingInTextInput()
    {
        Assert.True(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkE,
            layoutProducesCharacter: true,
            isRightAltDown: false,
            isLeftAltDown: true,
            isTextInputFocused: true));
    }

    [Fact]
    public void AllowsCtrlAltWhenActiveLayoutProducesNoCharacter()
    {
        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkE,
            layoutProducesCharacter: false,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: true));

        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkE,
            layoutProducesCharacter: false,
            isRightAltDown: false,
            isLeftAltDown: true,
            isTextInputFocused: true));
    }

    [Fact]
    public void AllowsPhysicalLeftCtrlLeftAltOutsideTextInput()
    {
        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkE,
            layoutProducesCharacter: true,
            isRightAltDown: false,
            isLeftAltDown: true,
            isTextInputFocused: false));
    }

    [Fact]
    public void AllowsNavigationAndNonCtrlAltShortcuts()
    {
        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: true,
            virtualKey: VkLeft,
            layoutProducesCharacter: true,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: true));

        Assert.False(ShortcutGuard.ShouldIgnoreForAltGr(
            isCtrlAltOnly: false,
            virtualKey: VkE,
            layoutProducesCharacter: true,
            isRightAltDown: true,
            isLeftAltDown: false,
            isTextInputFocused: true));
    }

    [Theory]
    [InlineData(VkSpace, true)]
    [InlineData(0x30, true)]
    [InlineData(0x39, true)]
    [InlineData(0x41, true)]
    [InlineData(0x5A, true)]
    [InlineData(186, true)]
    [InlineData(192, true)]
    [InlineData(219, true)]
    [InlineData(222, true)]
    [InlineData(226, true)]
    [InlineData(VkLeft, false)]
    [InlineData(0x70, false)] // F1
    public void ClassifiesAltGrTextKeys(int virtualKey, bool expected)
    {
        Assert.Equal(expected, ShortcutGuard.IsAltGrTextKey(virtualKey));
    }

    [Theory]
    [InlineData(-1, '\0', true)] // dead key
    [InlineData(1, 'ę', true)]
    [InlineData(1, '\u0005', false)] // control char
    [InlineData(0, '\0', false)] // no mapping (e.g. US English Ctrl+Alt+E)
    public void ClassifiesToUnicodeExResult(int result, char firstChar, bool expected)
    {
        Assert.Equal(expected, ShortcutGuard.ProducesPrintableCharacter(result, firstChar));
    }
}
