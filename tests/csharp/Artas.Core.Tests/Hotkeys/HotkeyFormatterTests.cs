using Artas.Core.Hotkeys;
using Xunit;

namespace Artas.Core.Tests.Hotkeys;

public sealed class HotkeyFormatterTests
{
    [Fact]
    public void Canonical_UsesStableModifierOrderAndLowercaseKey()
    {
        Assert.Equal("ctrl+alt+space", HotkeyFormatter.Canonical(HotkeySpec.Parse("alt+ctrl+space")));
        Assert.Equal("ctrl+alt+shift+win+k", HotkeyFormatter.Canonical(HotkeySpec.Parse("win+shift+alt+ctrl+k")));
        Assert.Equal("f9", HotkeyFormatter.Canonical(HotkeySpec.Parse("f9")));
    }
}
