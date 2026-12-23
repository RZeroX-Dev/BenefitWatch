using BenefitWatch.Infrastructure;
using Xunit;

namespace BenefitWatch.Tests;

public sealed class AppInfoTests
{
    [Theory]
    [InlineData("1.3.1", "1.3.1")]
    [InlineData("1.3.1-rc.1", "1.3.1-rc.1")]
    [InlineData("1.3.1+0123abc", "1.3.1")]
    [InlineData("1.3.1-rc.1+0123abc", "1.3.1-rc.1")]
    public void Keeps_the_pre_release_part_and_drops_the_commit(string informationalVersion, string expected) =>
        Assert.Equal(expected, AppInfo.WithoutBuildMetadata(informationalVersion));
}
