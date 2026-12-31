using Content.Client.Chat;
using Content.Client._DeepLagoon.WebUI;
using Content.Shared._DeepLagoon.Speech;
using Content.Shared.Chat;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.Tests.Client;

[TestFixture]
public sealed class ChatNameColorTests
{
    private const string Name = "[ChatName=#FFC041]Баззи[/ChatName]";
    private const string Message = "[color=#9F98FF]Радио [bold]" + Name + "[/bold] говорит, «Баззи»[/color]";

    [TestCase("#ffc041", "#FFC041")]
    [TestCase("#abc", "")]
    [TestCase("#000000", "#000000")]
    [TestCase("#FFC04180", "")]
    [TestCase("#FFFFFG", "")]
    [TestCase("#FFFFF]", "")]
    [TestCase("red", "")]
    public void OnlyOpaqueRgbIsStored(string input, string expected)
    {
        Assert.That(new SpeechBarkSettings { ChatNameColor = input }.Sanitize().ChatNameColor, Is.EqualTo(expected));
    }

    [Test]
    public void OnlySpeakerIsColoredAndHighlightsStayInside()
    {
        var rendered = ChatNameMarkup.Render(Message, Color.Black);
        Assert.That(rendered, Is.EqualTo(Message.Replace(Name, "[color=#FFC041]Баззи[/color]")));
        Assert.That(ChatNameMarkup.Render(Message, null), Is.EqualTo(Message.Replace(Name, "Баззи")));
        Assert.That(ChatNameMarkup.Render(FormattedMessage.EscapeText(Name), Color.Black),
            Is.EqualTo(FormattedMessage.EscapeText(Name)));
        var speech = new ChatMessage(ChatChannel.Local, "test", $"[Name]{Name}[/Name]", NetEntity.Invalid, null);
        speech.WrappedMessage = SharedChatSystem.InjectTagAroundString(speech, "Баззи", "color", "#00FFFF");
        Assert.That(ChatNameMarkup.Render(speech.WrappedMessage, Color.Black),
            Does.Contain("[color=#FFC041][color=#00FFFF]Баззи[/color][/color]"));
        var html = WebChatMessageFormatter.BuildPayload(speech);
        Assert.That(html, Does.Contain("#00FFFF").And.Not.Contain("#FFC041").And.Not.Contain("ChatName"));
    }

    [Test]
    public void ChangingThemeRecomputesHistoryFromTheOriginalColor()
    {
        var radio = new ChatMessage(ChatChannel.Radio, "test", Message, NetEntity.Invalid, null);
        var cache = new WebChatMessageCache();
        cache.SetBackground(Color.Black);
        var dark = cache.HistoryUpdate(new[] { radio }, false);
        Assert.That(dark, Does.Contain("#FFC041").And.Contain("#9F98FF"));
        Assert.That(cache.SetBackground(Color.White), Is.True);
        Assert.That(cache.HistoryUpdate(new[] { radio }, false), Does.Not.Contain("#FFC041").And.Contain("#9F98FF"));
        Assert.That(cache.SetBackground(Color.White), Is.False);
        cache.SetBackground(Color.Black);
        Assert.That(cache.HistoryUpdate(new[] { radio }, false), Is.EqualTo(dark));
        Assert.That(radio.WrappedMessage, Is.EqualTo(Message));
        Assert.That(ChatNameMarkup.Readable(Color.Black, Color.Black).RByte, Is.GreaterThanOrEqualTo(117));
        Assert.That(ChatNameMarkup.Readable(Color.White, Color.White).RByte, Is.LessThanOrEqualTo(118));
    }
}
