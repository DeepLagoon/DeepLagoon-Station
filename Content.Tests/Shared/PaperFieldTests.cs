using System;
using System.Linq;
using Content.Shared.Paper;
using NUnit.Framework;
using Robust.Shared.Utility;

namespace Content.Tests.Shared;

[TestFixture]
public sealed class PaperFieldTests
{
    [Test]
    public void ReplacesOnlyOneRealFieldAndPreservesOriginalMarkup()
    {
        const string prefix = @"\[field] [color=#aBcDeF]ФИО: [field][/color]  ";
        const string source = prefix + "[bold][field][/bold]";
        const string value = @"  [field] [bold]Тест[/bold] \ А  ";
        var index = source.LastIndexOf(PaperFields.Marker, StringComparison.Ordinal);
        Assert.That(PaperFields.TryFill(source, index, value, out var result), Is.True);
        Assert.That(result, Is.EqualTo(prefix + "[bold]" + FormattedMessage.EscapeText(value.Trim()) + "[/bold]"));
        Assert.That(FormattedMessage.RemoveMarkupPermissive(result), Does.EndWith(value.Trim()));
        Assert.That(PaperFields.Format(result).Count(n => n.Attributes.ContainsKey(PaperFields.OffsetAttribute)), Is.EqualTo(1));
        Assert.That(PaperFields.TryFill(result, index, "Заново", out _), Is.False);
        Assert.That(PaperFields.TryFill(result, 1, "Заново", out _), Is.False);
        Assert.That(PaperFields.TryFill(@"\\[field]", 2, "Да", out var escaped), Is.True);
        Assert.That(escaped, Is.EqualTo(@"\\Да"));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("А\nБ")]
    [TestCase("А\rБ")]
    [TestCase("А\u2028Б")]
    [TestCase("\u2029Б")]
    [TestCase("А\tБ")]
    public void InvalidAnswersLeaveTemplateIntact(string value)
    {
        Assert.That(PaperFields.TryFill("[field]", 0, value, out var result), Is.False);
        Assert.That(result, Is.EqualTo("[field]"));
    }

    [Test]
    public void CountsUnicodeScalarsAndRequiresTheExactOffset()
    {
        var full = new string('Я', 127) + "🚀";
        Assert.That(PaperFields.TryFill("[field]", 0, full, out var text), Is.True);
        Assert.That(text, Is.EqualTo(full));
        Assert.That(PaperFields.TryFill("[field]", 0, full + "Я", out _), Is.False);
        foreach (var invalid in new[] { int.MinValue, -1, 1, 6, 7, int.MaxValue })
            Assert.That(PaperFields.TryFill("[field]", invalid, "Да", out _), Is.False);

        Assert.That(PaperFields.TryFill("[color=\"[field]\"]", 8, "Да", out _), Is.False);
        Assert.That(PaperFields.TryFill("Привет!", 0, "Да", out _), Is.False);
    }

    [Test]
    public void TextCannotCombineWithSurroundingBracketsToCreateMarkup()
    {
        Assert.That(PaperFields.TryFill("[[field]]", 1, "field", out var result), Is.False);
        Assert.That(result, Is.EqualTo("[[field]]"));
        Assert.That(PaperFields.TryFill("[bo[field]d]", 3, "l", out _), Is.False);
        Assert.That(PaperFields.TryFill(@"\[[field]]", 2, "bold", out var escaped), Is.True);
        Assert.That(FormattedMessage.RemoveMarkupPermissive(escaped), Is.EqualTo("[bold]"));
        Assert.That(PaperFields.TryFill("[ ] ФИО: [field]", 9, "Иван", out var ordinary), Is.True);
        Assert.That(ordinary, Is.EqualTo("[ ] ФИО: Иван"));
    }

    [Test]
    public void CheckboxChangesOnlyOneMarkerAndRebindsNearbyFields()
    {
        const string prefix = @"\[checkbox] [color=#aBcDeF]Документы ";
        const string original = prefix + "[checkbox][/color][checked][field][checkbox]";
        const string marked = prefix + "[checked][/color][checked][field][checkbox]";
        Assert.That(PaperFields.TrySetCheckbox(original, prefix.Length, true, out var updated), Is.True);
        Assert.That(updated, Is.EqualTo(marked));
        Assert.That(PaperFields.TrySetCheckbox(updated, prefix.Length, true, out _), Is.False);
        Assert.That(PaperFields.TrySetCheckbox(updated, prefix.Length, false, out var reverted), Is.True);
        Assert.That(reverted, Is.EqualTo(original));

        var index = updated.IndexOf(PaperFields.Marker, StringComparison.Ordinal);
        Assert.That(PaperFields.TryFill(updated, index, "[checkbox][checked]", out var filled), Is.True);
        Assert.That(PaperFields.Format(filled).Count(n => n.Attributes.ContainsKey(PaperFields.OffsetAttribute)),
            Is.EqualTo(3), "Plain field answers cannot create additional controls.");
        var last = filled.LastIndexOf(PaperFields.Checkbox, StringComparison.Ordinal);
        Assert.That(PaperFields.TrySetCheckbox(filled, last, true, out var final), Is.True);
        Assert.That(final, Is.EqualTo(prefix + @"[checked][/color][checked]\[checkbox]\[checked][checked]"));
    }

    [TestCase("[checkbox]", 0, false)]
    [TestCase("[checked]", 0, true)]
    [TestCase("[checkbox]", 1, true)]
    [TestCase("[checkbox]", -1, true)]
    [TestCase("[checkbox]", int.MaxValue, true)]
    [TestCase(@"\[checkbox]", 1, true)]
    [TestCase(@"\[checked]", 1, false)]
    [TestCase("[color=\"[checkbox]\"]", 8, true)]
    [TestCase("[field]     ", 0, true)]
    public void RejectsWrongCheckboxTargets(string original, int offset, bool check)
    {
        Assert.That(PaperFields.TrySetCheckbox(original, offset, check, out var result), Is.False);
        Assert.That(result, Is.EqualTo(original));
    }

    [Test]
    public void OnlyReadersReceiveTheCurrentRevision()
    {
        var paper = new PaperComponent { Content = "[field]" };
        var original = paper.Revision;
        var reader = new PaperComponent.PaperComponentState(paper, true);
        Assert.That(reader.Revision, Is.EqualTo(original));
        Assert.That(new PaperComponent.PaperComponentState(paper, false).Revision, Is.Zero);
        paper.Content = "Замена";
        paper.Content = "[field]";
        Assert.That(paper.Revision, Is.GreaterThan(original));
    }
}
