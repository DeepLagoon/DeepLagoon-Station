using System;
using System.Net;
using Content.Server.Database;
using Content.Server.Info;
using Content.Shared.CCVar;
using Content.Shared.Info;
using Moq;
using NUnit.Framework;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.IoC;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Tests.Server;

[TestFixture]
public sealed class RulesManagerTests
{
    [TestCase(null, false, null, false, TestName = "FirstConnectionSyncsRulesWithoutPopupByDefault")]
    [TestCase(true, false, null, true)]
    [TestCase(true, false, 1, false)]
    [TestCase(true, false, 61, true)]
    [TestCase(true, true, null, false)]
    public void ConnectionSyncsRules(bool? enabled, bool local, int? daysSinceRead, bool showPopup)
    {
        var db = new Mock<IServerDbManager>();
        var net = new Mock<INetManager>();
        var channel = new Mock<INetChannel>();
        var address = local ? IPAddress.Loopback : IPAddress.Parse("192.0.2.1");
        channel.SetupGet(c => c.RemoteEndPoint).Returns(new IPEndPoint(address, 1212));
        DateTimeOffset? lastRead = daysSinceRead is { } days ? DateTimeOffset.UtcNow.AddDays(-days) : null;
        db.Setup(d => d.GetLastReadRules(channel.Object.UserId)).ReturnsAsync(lastRead);

        var cfg = new Mock<IConfigurationManager>();
        cfg.Setup(c => c.GetCVar(CCVars.RulesEnabled)).Returns(enabled ?? CCVars.RulesEnabled.DefaultValue);
        cfg.Setup(c => c.GetCVar(CCVars.RulesExemptLocal)).Returns(true);
        cfg.Setup(c => c.GetCVar(CCVars.RulesFile)).Returns("CoreRuleset");
        cfg.Setup(c => c.GetCVar(CCVars.RulesWaitTime)).Returns(12f);
        var deps = IDependencyCollection.Create();
        deps.RegisterInstance<IConfigurationManager>(cfg.Object);
        deps.RegisterInstance<INetManager>(net.Object);
        deps.RegisterInstance<IServerDbManager>(db.Object);
        deps.Register<RulesManager>();
        deps.BuildGraph();
        deps.Resolve<RulesManager>().Initialize();

        net.Raise(n => n.Connected += null, new NetChannelArgs(channel.Object));

        net.Verify(n => n.ServerSendMessage(It.Is<SendRulesInformationMessage>(m =>
            m.CoreRules == "CoreRuleset" && m.PopupTime == 12f && m.ShouldShowRules == showPopup),
            channel.Object), Times.Once);
        if (enabled != true || local)
            db.VerifyNoOtherCalls();
    }

    [Test]
    public void ShowRulesCommandStillOpensPopupWithAutomaticDisplayDisabled()
    {
        var net = new Mock<INetManager>();
        var channel = Mock.Of<INetChannel>();
        var session = Mock.Of<ICommonSession>(s => s.Channel == channel);
        var players = new Mock<IPlayerManager>();
        players.Setup(p => p.TryGetSessionByUsername("Player", out session)).Returns(true);
        var cfg = new Mock<IConfigurationManager>();
        cfg.Setup(c => c.GetCVar(CCVars.RulesEnabled)).Returns(false);
        cfg.Setup(c => c.GetCVar(CCVars.RulesFile)).Returns("CoreRuleset");
        var deps = IDependencyCollection.Create();
        deps.RegisterInstance<IConfigurationManager>(cfg.Object);
        deps.RegisterInstance<INetManager>(net.Object);
        deps.RegisterInstance<IPlayerManager>(players.Object);
        deps.Register<ShowRulesCommand>();
        deps.BuildGraph();

        deps.Resolve<ShowRulesCommand>().Execute(Mock.Of<IConsoleShell>(), "Player 5", ["Player", "5"]);

        net.Verify(n => n.ServerSendMessage(It.Is<SendRulesInformationMessage>(m =>
            m.ShouldShowRules && m.CoreRules == "CoreRuleset" && m.PopupTime == 5f), channel), Times.Once);
    }
}
