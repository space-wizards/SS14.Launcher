using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Serilog;

namespace SS14.Launcher.Utility;

/// <summary>
/// Stops files in the game's user data directory from being executed.
/// </summary>
/// <remarks>
/// This not NOT a guarantee. There are ways around this, it just makes it marginally harder.
/// Only really relevant for Windows, in theory any files written on Linux should already be
/// non-executable...
/// </remarks>
public static class GameDataExecuteBlock
{
    public static void Apply()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Must match UserDataDir in RobustToolbox.
        // Apply this to the directory above it and die, since then engines don't work anymore :p
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Space Station 14",
            "data");

        try
        {
            ApplyTo(path);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Unable to block execution of files in game data directory {Path}", path);
        }
    }

    private static void ApplyTo(string path)
    {
        var directory = Directory.CreateDirectory(path);
        var security = directory.GetAccessControl(AccessControlSections.Access);

        var rule = new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.ExecuteFile,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.InheritOnly,
            AccessControlType.Deny);

        // Setting permissions updates every existing file, so avoid doing it on each launch.
        var exists = security
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == rule.AccessControlType
                      && r.IdentityReference == rule.IdentityReference
                      && r.FileSystemRights.HasFlag(rule.FileSystemRights)
                      && r.InheritanceFlags.HasFlag(rule.InheritanceFlags)
                      && !r.PropagationFlags.HasFlag(PropagationFlags.NoPropagateInherit));

        if (exists)
            return;

        security.AddAccessRule(rule);
        directory.SetAccessControl(security);
        Log.Information("Blocked execution of files in game data directory {Path}", path);
    }
}
