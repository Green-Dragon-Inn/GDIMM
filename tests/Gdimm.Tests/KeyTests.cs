using Gdimm.Core;
using Xunit;

namespace Gdimm.Tests;

public class KeyTests
{
    [Theory]
    [InlineData("Alt", 18)]
    [InlineData("ctrl", 17)]
    [InlineData("Shift", 16)]
    [InlineData("LeftAlt", 164)]
    [InlineData("F8", 119)]
    public void A_modifier_is_a_key_with_a_name(string name, int code)
    {
        Assert.True(KeyNames.TryParse(name, out var found));
        Assert.Equal(code, found);
        Assert.Equal(name, KeyNames.Name(code), ignoreCase: true);
    }
}
