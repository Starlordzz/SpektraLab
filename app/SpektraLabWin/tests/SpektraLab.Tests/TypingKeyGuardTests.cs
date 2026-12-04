using SpektraLab.Core.Session;
using Xunit;

namespace SpektraLab.Tests;

public sealed class TypingKeyGuardTests
{
    [Theory]
    [InlineData("C")]
    [InlineData("O")]
    [InlineData("F")]
    [InlineData("Oem5")]
    [InlineData("Space")]
    [InlineData("D1")]
    [InlineData("Delete")]
    [InlineData("Left")]
    [InlineData("Right")]
    public void SuppressesSingleKeyShortcutsWhenTextInputFocused(string key)
    {
        Assert.Equal(
            AppShortcutAction.None,
            ShortcutRouter.Resolve(key, ctrl: false, shift: false, alt: false, isTextInputFocused: true));
    }

    [Fact]
    public void RetainsTextUndoAndRedoWhileLeavingExportAvailable()
    {
        Assert.Equal(AppShortcutAction.ToggleCrop, ShortcutRouter.Resolve("C", false, false, false, false));
        Assert.Equal(AppShortcutAction.ToggleMaskOverlay, ShortcutRouter.Resolve("O", false, false, false, false));
        Assert.Equal(AppShortcutAction.CompareHold, ShortcutRouter.Resolve("Oem5", false, false, false, false));

        Assert.Equal(AppShortcutAction.None, ShortcutRouter.Resolve("Z", true, false, false, true));
        Assert.Equal(AppShortcutAction.None, ShortcutRouter.Resolve("Z", true, true, false, true));
        Assert.Equal(AppShortcutAction.Export, ShortcutRouter.Resolve("E", true, false, false, true));
    }
}
