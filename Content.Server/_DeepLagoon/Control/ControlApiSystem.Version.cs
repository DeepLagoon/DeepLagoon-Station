using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Robust.Server.ServerStatus;

namespace Content.Server._DeepLagoon.Control;

public sealed partial class ControlApiSystem
{
    // Called only after the private Control endpoint's loopback and authorization checks.
    // Disk markers can already describe a different build while this process is running.
    internal static object Capabilities() => new
    {
        version = 1,
        parking_online = true,
        apartment_catalog = true,
        private_loadouts = true,
        lagoon_sites = true,
        parking_compensation_snapshot_version = 2,
        runtime_version = new
        {
            schema = 1,
            pid = Environment.ProcessId,
            start_ticks = ProcessStartTicks(),
            commit = AssemblyCommit(typeof(ControlApiSystem).Assembly),
            engine_commit = AssemblyCommit(typeof(IStatusHost).Assembly),
        },
    };

    private static string? AssemblyCommit(Assembly assembly) =>
        ParseCommit(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    internal static string? ParseCommit(string? version)
    {
        if (version == null || version.Length < 42 || version.IndexOf('+') != version.Length - 41)
            return null;

        var sha = version[^40..];
        foreach (var c in sha)
        {
            if (!char.IsAsciiHexDigit(c))
                return null;
        }

        return sha.ToLowerInvariant();
    }

    private static long? ProcessStartTicks()
    {
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            return ParseStartTicks(File.ReadAllText("/proc/self/stat"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static long? ParseStartTicks(string stat)
    {
        // Field 2 (comm) can itself contain spaces and closing parentheses.
        var end = stat.LastIndexOf(')');
        if (end < 0)
            return null;
        var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 19 &&
               long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
               ticks > 0 ? ticks : null;
    }
}
