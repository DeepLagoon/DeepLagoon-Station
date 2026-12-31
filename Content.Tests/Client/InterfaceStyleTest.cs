using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Content.Client._DeepLagoon.WebUI;
using Content.Shared._DeepLagoon.WebUI;
using NUnit.Framework;

namespace Content.Tests.Client;

[TestFixture]
public sealed class InterfaceStyleTest
{
    [TestCase(0, false, false)]
    [TestCase(1, true, true)]
    [TestCase(2, true, false)]
    [TestCase(-1, false, false)]
    [TestCase(99, false, false)]
    public void OnlyExplicitChoicesDismissOnboarding(int style, bool chosen, bool tgui)
    {
        Assert.That(WebUiCVars.HasChosenStyle(style), Is.EqualTo(chosen));
        Assert.That(WebUiCVars.UseTgui(style), Is.EqualTo(tgui));
    }

    [Test]
    public void WindowChoicesRemainIndependentAndOverrideBothGlobalDefaults()
    {
        var saved = WindowInterfaceStyle.WithChoice("", "LatheConsole", true);
        saved = WindowInterfaceStyle.WithChoice(saved, "VendingMachine", false);
        Assert.That(WindowInterfaceStyle.Resolve(saved, "LatheConsole", 2), Is.True);
        Assert.That(WindowInterfaceStyle.Resolve(saved, "VendingMachine", 1), Is.False);
        Assert.That(WindowInterfaceStyle.Resolve(saved, "BatteryStorage", 1), Is.True);
        Assert.That(WindowInterfaceStyle.Resolve(saved, "BatteryStorage", 2), Is.False);
        saved = WindowInterfaceStyle.WithChoice(saved, "LatheConsole", false);
        Assert.That(saved.Split(';').Length, Is.EqualTo(2));
        Assert.That(WindowInterfaceStyle.Resolve(saved, "LatheConsole", 1), Is.False);
        Assert.That(WindowInterfaceStyle.Resolve(saved, "VendingMachine", 1), Is.False);
        Assert.That(WindowInterfaceStyle.Resolve("LatheConsoleExtra=1;broken;LatheConsole=99", "LatheConsole", 2), Is.False);
    }

    [Test]
    public void EveryProductionTguiHasANativeView()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "TGUI", "packages"))) directory = directory.Parent;
        Assert.That(directory, Is.Not.Null);
        // Interfaces that restore the original strongly typed SS14 window.
        var typed = new HashSet<string> { "CharacterEditor", "CharacterCatalog", "CharacterColorPicker", "ChatComposer", "ShuttleConsole", "ShipRadarConsole", "GhostRoles", "GhostTeleport", "Jukebox", "Music", "VendingMachine", "LatheConsole", "ResearchConsole", "BatteryStorage", "PortableGenerator", "DiskConsole", "Pda", "BackpackReview", "AhelpTicket", "PsiSpectrometer", "ModsuitPanel", "PsiRegistry" };
        var names = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(directory!.FullName, "Content.Client"), "*.cs", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(source, "(?:Set(?:Incremental)?State\\(|const string InterfaceName = )\"([^\"]+)\""))
            {
                if (!match.Value.StartsWith("const") && ArgumentCount(source, source.IndexOf('(', match.Index)) > 3)
                    continue;
                names.Add(match.Groups[1].Value);
                if (match.Groups[1].Value == "PsiRegistry")
                {
                    var host = File.ReadAllText(Path.Combine(directory.FullName, "Content.Client", "_DeepLagoon", "Mantis", "PsiRegistryUi.cs"));
                    Assert.That(host, Does.Contain("new PsiRegistryUiFragment()"));
                    Assert.That(host, Does.Contain("WindowInterfaceStyle.Attach("));
                    continue;
                }
                if (typed.Contains(match.Groups[1].Value))
                    Assert.That(source.Contains("SetNativeFallback") || source.Contains("new CivilianConsoleHost"), Is.True, $"{file} must wire the native counterpart");
            }
        }
        Assert.That(names.Count, Is.GreaterThan(15));
        Assert.That(names.Where(name => !typed.Contains(name) && !NativeInterfacePanel.Supports(name)), Is.Empty,
            "New TGUI interfaces require a native view or a registered typed fallback.");
    }

    [TestCase("SetState(\"stopped\", null, 0f, 0f, music.Gain, false, 0)", 7)]
    [TestCase("SetState(\"BackpackReview\", new TguiData().String(\"x\", \"a,b\").ToString(), title)", 3)]
    [TestCase("SetIncrementalState(\"PsiRegistry\", Build(state))", 2)]
    public void StateMethodsAreDistinguishedByTheirActualArgumentCount(string source, int expected)
    {
        Assert.That(ArgumentCount(source, source.IndexOf('(')), Is.EqualTo(expected));
    }

    private static int ArgumentCount(string source, int start)
    {
        var depth = 1;
        var count = 1;
        var quoted = false;
        var escaped = false;
        for (var i = start + 1; i < source.Length; i++)
        {
            var c = source[i];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
                continue;
            }
            if (c == '"') quoted = true;
            else if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') { if (--depth == 0) return count; }
            else if (c == ',' && depth == 1) count++;
        }
        throw new InvalidDataException("Unclosed state invocation");
    }

    [Test]
    public void NativeStatePreservesTextAndRejectsNonFiniteNumbers()
    {
        var data = NativeUiData.Parse("{\"name\":\"Игрок <тест>\",\"pending\":true,\"items\":[{\"id\":\"a\"}],\"x\":\"NaN\"}");
        Assert.That(data.String("name"), Is.EqualTo("Игрок <тест>"));
        Assert.That(data.Bool("pending"), Is.True);
        Assert.That(data.Array("items").Single().String("id"), Is.EqualTo("a"));
        Assert.That(data.Float("x"), Is.Zero);
    }
}
