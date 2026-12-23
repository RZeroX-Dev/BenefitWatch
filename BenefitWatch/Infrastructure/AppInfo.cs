using System.Reflection;

namespace BenefitWatch.Infrastructure;

internal static class AppInfo
{
    /// <summary>
    /// The version including any pre-release part, such as "1.3.1-rc.1". It comes from &lt;Version&gt; in
    /// BenefitWatch.csproj, or -p:Version when publishing a release. The assembly version can't be used here
    /// because it only holds numbers.
    /// </summary>
    public static string Version { get; } = WithoutBuildMetadata(
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);

    /// <summary>Drops the "+commit" part that the .NET SDK adds to the end of the version.</summary>
    internal static string WithoutBuildMetadata(string version) => version.Split('+')[0];
}
