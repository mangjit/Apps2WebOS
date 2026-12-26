using Apps2WebOS.Core.Models;

namespace Apps2WebOS.Core.Packaging;

public sealed record InstallGuardWarning(
    string Title,
    string Message,
    string? ConflictingAppIdToUninstall = null,
    bool IsBlocking = false);

/// <summary>
/// Pre-install safety & conflict checks modeled after Apps2Samsung.Services.InstallGuards.
/// </summary>
public static class WebOsInstallGuards
{
    public static IReadOnlyList<InstallGuardWarning> Evaluate(
        AppCatalogEntry entry,
        WebOsDevice device,
        IReadOnlyList<InstalledApp> installedApps)
    {
        var warnings = new List<InstallGuardWarning>();

        // 1. Root requirement warning on non-rooted Dev Mode TVs
        if (entry.RootRequirement == RootRequirement.Required &&
            device.ConnectionMode != WebOsConnectionMode.RootSsh)
        {
            warnings.Add(new InstallGuardWarning(
                "Root Access Required",
                $"{entry.Title} requires a rooted LG TV (SSH on port 22). Installing it under standard Developer Mode usually fails or will not function."));
        }
        else if (entry.RootRequirement == RootRequirement.Optional &&
                 device.ConnectionMode != WebOsConnectionMode.RootSsh)
        {
            warnings.Add(new InstallGuardWarning(
                "Root Optional",
                $"{entry.Title} works in Developer Mode without root, though some extra features require root."));
        }

        // 2. Official YouTube conflict check (youtube.leanback.v4)
        if (string.Equals(entry.Id, "youtube.leanback.v4", StringComparison.OrdinalIgnoreCase))
        {
            var existing = installedApps.FirstOrDefault(a =>
                string.Equals(a.Id, "youtube.leanback.v4", StringComparison.OrdinalIgnoreCase));
            var looksOfficial = existing is not null &&
                                (string.IsNullOrWhiteSpace(existing.Vendor) ||
                                 existing.Vendor.Contains("Google", StringComparison.OrdinalIgnoreCase) ||
                                 existing.Vendor.Contains("LG", StringComparison.OrdinalIgnoreCase) ||
                                 !existing.Title.Contains("AdFree", StringComparison.OrdinalIgnoreCase));

            if (looksOfficial)
            {
                warnings.Add(new InstallGuardWarning(
                    "Official YouTube Conflict",
                    "YouTube AdFree shares the package ID 'youtube.leanback.v4' with the official LG Content Store YouTube app. Uninstall the official YouTube app first or installation will fail.",
                    ConflictingAppIdToUninstall: "youtube.leanback.v4"));
            }
        }

        return warnings;
    }
}
