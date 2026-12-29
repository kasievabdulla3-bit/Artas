using Artas.Core.Hotkeys;
using Xunit;

namespace Artas.Core.Tests.Hotkeys;

public sealed class HotkeyMatcherTests
{
    [Fact]
    public void Matches_RequiresExactKeyAndModifiers()
    {
        var spec = HotkeySpec.Parse("ctrl+alt+space");

        Assert.True(HotkeyMatcher.Matches(spec, 0x20, ctrl: true, alt: true, shift: false, meta: false));
        Assert.False(HotkeyMatcher.Matches(spec, 0x41, ctrl: true, alt: true, shift: false, meta: false));
        Assert.False(HotkeyMatcher.Matches(spec, 0x20, ctrl: true, alt: false, shift: false, meta: false));
        Assert.False(HotkeyMatcher.Matches(spec, 0x20, ctrl: true, alt: true, shift: true, meta: false));
    }

    [Fact]
    public void Matches_TreatsMetaAsWindowsModifier()
    {
        var spec = HotkeySpec.Parse("win+alt+k");

        Assert.True(HotkeyMatcher.Matches(spec, 'K', ctrl: false, alt: true, shift: false, meta: true));
        Assert.False(HotkeyMatcher.Matches(spec, 'K', ctrl: false, alt: true, shift: false, meta: false));
    }
}
