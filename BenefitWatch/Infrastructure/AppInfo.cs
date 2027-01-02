using System.Reflection;

namespace BenefitWatch.Infrastructure;

internal static class AppInfo
{
    /// <summary>
    /// The version including any pre-release part, such as "1.4.0-rc.1", without the "+commit" part that the
    /// .NET SDK adds. It comes from &lt;Version&gt; in BenefitWatch.csproj, or -p:Version when publishing a
    /// release. The assembly version can't be used here because it only holds numbers.
    /// </summary>
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";
}
