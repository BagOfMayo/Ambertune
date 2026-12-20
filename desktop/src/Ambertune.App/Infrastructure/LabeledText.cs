using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Ambertune.App.Infrastructure;

/// <summary>One part of a labelled line: "Released" 2019, "by" Neon Harbor; <see cref="Strong"/> parts are bold.</summary>
public sealed record LabeledPart(string? Label, string Value, bool Strong = false)
{
    public override string ToString() => Label is null ? Value : $"{Label} {Value}";
}

/// <summary>
/// Shows a line of <see cref="LabeledPart"/>s in a TextBlock: each label in the muted colour, then its value, the parts
/// apart by <see cref="SeparatorProperty"/>. So every word says what it is ("Single", "by", "Released"…).
/// </summary>
public static class LabeledText
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "Parts", typeof(IEnumerable<LabeledPart>), typeof(LabeledText), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty SeparatorProperty = DependencyProperty.RegisterAttached(
        "Separator", typeof(string), typeof(LabeledText), new PropertyMetadata("  ·  ", OnChanged));

    public static IEnumerable<LabeledPart>? GetParts(DependencyObject element) => (IEnumerable<LabeledPart>?)element.GetValue(PartsProperty);

    public static void SetParts(DependencyObject element, IEnumerable<LabeledPart>? value) => element.SetValue(PartsProperty, value);

    public static string GetSeparator(DependencyObject element) => (string)element.GetValue(SeparatorProperty);

    public static void SetSeparator(DependencyObject element, string value) => element.SetValue(SeparatorProperty, value);

    /// <summary>The line as plain text ("Single BERSERK -Forces-  ·  by Susumu Hirasawa").</summary>
    public static string Join(IEnumerable<LabeledPart> parts, string separator = "  ·  ") => string.Join(separator, parts);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock text)
        {
            return;
        }

        text.Inlines.Clear();
        var parts = GetParts(text)?.ToList() ?? [];
        var separator = GetSeparator(text);
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                text.Inlines.Add(Muted(separator));
            }

            if (parts[i].Label is { } label)
            {
                text.Inlines.Add(Muted(label + " "));
            }

            var value = new Run(parts[i].Value);
            if (parts[i].Strong)
            {
                value.FontWeight = FontWeights.SemiBold;
            }

            text.Inlines.Add(value);
        }

        System.Windows.Automation.AutomationProperties.SetName(text, Join(parts, separator));
    }

    private static Run Muted(string text)
    {
        var run = new Run(text);
        run.SetResourceReference(TextElement.ForegroundProperty, "TextMutedBrush");
        return run;
    }
}
