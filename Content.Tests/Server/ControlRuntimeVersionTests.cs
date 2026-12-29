using System;
using System.Text.Json;
using Content.Server._DeepLagoon.Control;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ControlRuntimeVersionTests
{
    [Test]
    public void FullSourceRevisionOnly()
    {
        var sha = new string('A', 40);
        Assert.That(ControlApiSystem.ParseCommit("1.2.3-preview+" + sha), Is.EqualTo(sha.ToLowerInvariant()));
        foreach (var invalid in new[] { null, "1.0", "1.0+123", "+" + sha, "1+" + sha + "-dirty",
                     "1+" + new string('z', 40), "1+tag+" + sha })
            Assert.That(ControlApiSystem.ParseCommit(invalid), Is.Null);
    }

    [Test]
    public void ProcIdentityUsesField22()
    {
        const string prefix = "112 (a) b) S 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 ";
        Assert.That(ControlApiSystem.ParseStartTicks(prefix + "4000000123 99"), Is.EqualTo(4000000123L));
        foreach (var invalid in new[] { "", prefix, prefix + "-1", prefix + "0", prefix + "abc" })
            Assert.That(ControlApiSystem.ParseStartTicks(invalid), Is.Null);
    }

    [Test]
    public void ExistingCapabilitiesStayAvailable()
    {
        var result = JsonSerializer.SerializeToElement(ControlApiSystem.Capabilities());
        Assert.That(result.GetProperty("parking_online").GetBoolean(), Is.True);
        Assert.That(result.GetProperty("parking_compensation_snapshot_version").GetInt32(), Is.EqualTo(2));
        var version = result.GetProperty("runtime_version");
        Assert.That(version.GetProperty("schema").GetInt32(), Is.EqualTo(1));
        Assert.That(version.GetProperty("pid").GetInt32(), Is.EqualTo(Environment.ProcessId));
        Assert.That(version.TryGetProperty("engine_commit", out _), Is.True);
        Assert.That(version.TryGetProperty("commit", out _), Is.True);
    }
}
