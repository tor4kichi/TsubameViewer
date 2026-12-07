using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Services.Store;
using Windows.Storage;
using Windows.System.Profile;

namespace Microsoft.Toolkit.Uwp.Helpers;

public sealed class SystemInformation
{
    const string VersionSettingKey = "TsubameViewer.WinUI.SystemInformation.Version";
    const string FirstRunSettingKey = "TsubameViewer.WinUI.SystemInformation.FirstRun";

    static readonly ApplicationDataContainer Settings = ApplicationData.Current.LocalSettings;

    public static SystemInformation Instance { get; } = new();

    SystemInformation()
    {
        ApplicationVersion = GetApplicationVersion();
        var previousVersionText = Settings.Values[VersionSettingKey] as string;
        PreviousVersionInstalled = Version.TryParse(previousVersionText, out var previousVersion)
            ? new PackageVersion
            {
                Major = checked((ushort)previousVersion.Major),
                Minor = checked((ushort)previousVersion.Minor),
                Build = checked((ushort)Math.Max(previousVersion.Build, 0)),
                Revision = checked((ushort)Math.Max(previousVersion.Revision, 0))
            }
            : ApplicationVersion;
        IsAppUpdated = previousVersionText is not null
            && previousVersionText != ApplicationVersion.ToFormattedString();
        IsFirstRun = !Settings.Values.ContainsKey(FirstRunSettingKey);
        Settings.Values[VersionSettingKey] = ApplicationVersion.ToFormattedString();
        Settings.Values[FirstRunSettingKey] = true;
    }

    public string ApplicationName => Package.Current.DisplayName;

    public PackageVersion ApplicationVersion { get; }

    public PackageVersion PreviousVersionInstalled { get; }

    public bool IsAppUpdated { get; }

    public bool IsFirstRun { get; }

    public string OperatingSystem => "Windows";

    public string OperatingSystemArchitecture => RuntimeInformation.OSArchitecture.ToString();

    public string OperatingSystemVersion => Environment.OSVersion.Version.ToString();

    public string DeviceFamily => AnalyticsInfo.VersionInfo.DeviceFamily;

    public void TrackAppUse(IActivatedEventArgs activatedEventArgs)
    {
        Settings.Values["TsubameViewer.WinUI.SystemInformation.LastActivationTime"] = DateTimeOffset.UtcNow;
    }

    public static async Task LaunchStoreForReviewAsync()
    {
        await StoreContext.GetDefault().RequestRateAndReviewAppAsync();
    }

    static PackageVersion GetApplicationVersion()
    {
        return Package.Current.Id.Version;
    }
}

public static class PackageVersionExtensions
{
    public static string ToFormattedString(this PackageVersion version, int fieldCount = 4)
    {
        var fields = new[] { version.Major, version.Minor, version.Build, version.Revision };
        return string.Join(".", fields.Take(Math.Clamp(fieldCount, 2, fields.Length)));
    }
}
