using BenefitWatch.Infrastructure;
using Xunit;

namespace BenefitWatch.Tests;

public sealed class AppInfoTests
{
    [Fact]
    public void Version_is_a_version_number_without_the_commit() =>
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", AppInfo.Version);
}
