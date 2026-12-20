using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Views;

/// <summary>
/// A new playlist: its name, and whether it's a playlist of chosen songs or a smart one (with its rules); or a smart
/// playlist's name and rules, to change them. While the rules change, it says how many songs match.
/// </summary>
public partial class PlaylistWindow : Window
{
    private readonly Func<SmartRules, int> _count;
    private readonly SmartRules _rules;
    private readonly List<RuleRow> _rows = [];
    private bool _tried; // Create/Save was pressed: rules that aren't filled in show in red from now on

    private PlaylistWindow(Window? owner, string title, string? message, string name, SmartRules rules, bool chooseKind, bool smart,
        string acceptText, Func<SmartRules, int> count)
    {
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _count = count;
        _rules = rules.Clone();
        Title = title;
        Heading.Text = title;
        Message.Text = message ?? "";
        Message.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        NameBox.Text = name;
        AcceptButton.Content = acceptText;
        KindChoice.Visibility = chooseKind ? Visibility.Visible : Visibility.Collapsed;
        foreach (var rule in _rules.Rules)
        {
            AddRow(rule);
        }

        LimitBox.Text = _rules.Limit is > 0 and var limit ? limit.ToString(CultureInfo.CurrentCulture) : "";
        (smart ? SmartOption : RegularOption).IsChecked = true;
        ShowKind();
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>What was chosen: the name, and a smart playlist's rules (null: a playlist of chosen songs).</summary>
    private PlaylistDraft? Result { get; set; }

    /// <summary>Asks for a new playlist's name and kind (and a smart one's rules); null if cancelled.</summary>
    /// <param name="smart">Start with "Smart playlist" chosen.</param>
    /// <param name="count">How many songs rules pick now.</param>
    public static PlaylistDraft? Create(Window? owner, string suggestedName, bool smart, Func<SmartRules, int> count)
    {
        var rules = new SmartRules { Seed = Random.Shared.Next(1, int.MaxValue) };
        rules.Rules.Add(new SmartRule { Field = SmartField.Genre, Operator = SmartOperator.Is });
        var window = new PlaylistWindow(owner, "New playlist", "Give your playlist a name.", suggestedName, rules, chooseKind: true, smart, "Create", count);
        return window.ShowDialog() == true ? window.Result : null;
    }

    /// <summary>Changes a smart playlist's name and rules; null if cancelled.</summary>
    public static PlaylistDraft? Edit(Window? owner, string name, SmartRules rules, Func<SmartRules, int> count)
    {
        var window = new PlaylistWindow(owner, "Edit smart playlist", null, name, rules, chooseKind: false, smart: true, "Save", count);
        return window.ShowDialog() == true ? window.Result : null;
    }

    private bool IsSmart => SmartOption.IsChecked == true;

    private void OnKindChosen(object sender, RoutedEventArgs e)
    {
        if (IsInitialized)
        {
            ShowKind();
        }
    }

    private void ShowKind()
    {
        RulesPanel.Visibility = IsSmart ? Visibility.Visible : Visibility.Collapsed;
        if (KindChoice.Visibility == Visibility.Visible)
        {
            Message.Text = IsSmart ? "Give it a name, and choose which songs go in it." : "Give your playlist a name.";
        }

        ErrorText.Visibility = Visibility.Collapsed;
        Changed();
    }

    // ---- Rules ----

    private void OnAddRule(object sender, RoutedEventArgs e)
    {
        // Like the last rule's field (a second genre, say), or the genre.
        var last = _rows.LastOrDefault()?.Rule;
        var field = last?.Field ?? SmartField.Genre;
        var row = AddRow(new SmartRule { Field = field, Operator = FirstOperator(field) });
        Changed();
        Dispatcher.BeginInvoke(() =>
        {
            row.Root.BringIntoView();
            (row.Value.IsVisible ? (Control)row.Value : row.FieldButton).Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private RuleRow AddRow(SmartRule rule)
    {
        var row = new RuleRow(rule);
        row.FieldButton.Click += (_, _) => Menus.OpenBelow(row.FieldButton, items =>
        {
            foreach (var field in SmartRuleText.Fields)
            {
                items.Add(Menus.Item(SmartRuleText.Field(field), field == row.Rule.Field ? "" : "", () => SetField(row, field)));
            }
        });
        row.OperatorButton.Click += (_, _) => Menus.OpenBelow(row.OperatorButton, items =>
        {
            foreach (var op in SmartPlaylistEngine.OperatorsFor(row.Rule.Field))
            {
                items.Add(Menus.Item(SmartRuleText.Operator(row.Rule.Field, op), op == row.Rule.Operator ? "" : "", () =>
                {
                    row.Rule.Operator = op;
                    row.Show();
                    Changed();
                }));
            }
        });
        row.Value.TextChanged += (_, _) =>
        {
            row.Rule.Value = row.Value.Text;
            Changed();
        };
        row.Value2.TextChanged += (_, _) =>
        {
            row.Rule.Value2 = row.Value2.Text;
            Changed();
        };
        row.RemoveButton.Click += (_, _) =>
        {
            _rows.Remove(row);
            RuleRows.Children.Remove(row.Root);
            Changed();
        };
        _rows.Add(row);
        RuleRows.Children.Add(row.Root);
        row.Show();
        return row;
    }

    private void SetField(RuleRow row, SmartField field)
    {
        var sameKind = SmartPlaylistEngine.KindOf(field) == SmartPlaylistEngine.KindOf(row.Rule.Field);
        row.Rule.Field = field;
        if (!SmartPlaylistEngine.OperatorsFor(field).Contains(row.Rule.Operator))
        {
            row.Rule.Operator = FirstOperator(field);
        }

        if (!sameKind)
        {
            row.Value.Text = "";
            row.Value2.Text = "";
        }

        row.Show();
        Changed();
    }

    // A new rule's comparison: the field's usual one ("is" for a genre: "Genre is Rock").
    private static SmartOperator FirstOperator(SmartField field) =>
        field == SmartField.Genre ? SmartOperator.Is : SmartPlaylistEngine.OperatorsFor(field)[0];

    private void OnMatchClick(object sender, RoutedEventArgs e) => Menus.OpenBelow(MatchButton, items =>
    {
        items.Add(Menus.Item("all", _rules.MatchAll ? "" : "", () => SetMatchAll(true)));
        items.Add(Menus.Item("any", _rules.MatchAll ? "" : "", () => SetMatchAll(false)));
    });

    private void SetMatchAll(bool all)
    {
        _rules.MatchAll = all;
        Changed();
    }

    private void OnOrderClick(object sender, RoutedEventArgs e) => Menus.OpenBelow(OrderButton, items =>
    {
        foreach (var order in SmartRuleText.Orders)
        {
            items.Add(Menus.Item(SmartRuleText.Order(order), order == _rules.Order ? "" : "", () =>
            {
                _rules.Order = order;
                if (order == SmartOrder.Random && _rules.Seed == 0)
                {
                    _rules.Seed = Random.Shared.Next(1, int.MaxValue);
                }

                Changed();
            }));
        }
    });

    private void OnLimitChanged(object sender, TextChangedEventArgs e) => Changed();

    /// <summary>The number of songs to keep: null for all (empty); false when what's typed isn't a number.</summary>
    private (bool Ok, int? Limit) ReadLimit()
    {
        var text = LimitBox.Text.Trim();
        if (text.Length == 0)
        {
            return (true, null);
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.CurrentCulture, out var limit) && limit > 0 ? (true, limit) : (false, null);
    }

    // Something changed: the texts, the marks and how many songs match.
    private void Changed()
    {
        if (!IsInitialized || CountText is null)
        {
            return;
        }

        MatchText.Text = _rules.MatchAll ? "all" : "any";
        OrderText.Text = SmartRuleText.Order(_rules.Order);
        MatchLine.Visibility = _rows.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        NoRulesText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleScroller.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var row in _rows)
        {
            row.Mark(_tried);
        }

        var (limitOk, limit) = ReadLimit();
        Mark(LimitBox, limitOk);
        if (!IsSmart)
        {
            return;
        }

        var rules = Current(limit: null);
        var matching = _count(rules);
        var incomplete = _rows.Count(r => !SmartPlaylistEngine.IsComplete(r.Rule));
        CountText.Text = (matching == 0
                ? "No songs match these rules now. The playlist fills itself when songs that match come along."
                : limit is { } keep && matching > keep
                    ? $"{matching:N0} songs match now; the playlist keeps the first {keep:N0}."
                    : $"{(matching == 1 ? "1 song matches" : $"{matching:N0} songs match")} now.")
            + (incomplete > 0 ? $" ({(incomplete == 1 ? "A rule isn't" : $"{incomplete} rules aren't")} filled in yet, so {(incomplete == 1 ? "it's" : "they're")} left out.)" : "");
    }

    private SmartRules Current(int? limit)
    {
        var rules = _rules.Clone();
        rules.Rules = _rows.Select(r => r.Rule.Clone()).ToList();
        rules.Limit = limit;
        return rules;
    }

    private static void Mark(TextBox box, bool ok)
    {
        if (ok)
        {
            box.ClearValue(BorderBrushProperty);
        }
        else
        {
            box.SetResourceReference(BorderBrushProperty, "ErrorBrush");
        }
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text;
        if (!IsSmart)
        {
            Result = new PlaylistDraft(name, null);
            DialogResult = true;
            return;
        }

        _tried = true;
        var (limitOk, limit) = ReadLimit();
        Changed();
        if (_rows.FirstOrDefault(r => !SmartPlaylistEngine.IsComplete(r.Rule)) is { } unfinished)
        {
            ErrorText.Text = "Fill in the rules marked in red, or remove them (the X at the end of the rule).";
            ErrorText.Visibility = Visibility.Visible;
            unfinished.Root.BringIntoView();
            unfinished.Value.Focus();
            return;
        }

        if (!limitOk)
        {
            ErrorText.Text = "Type how many songs to keep (a number), or leave it empty for all of them.";
            ErrorText.Visibility = Visibility.Visible;
            LimitBox.Focus();
            return;
        }

        Result = new PlaylistDraft(name, Current(limit));
        DialogResult = true;
    }

    /// <summary>One rule's row: field ▾, operator ▾, value (and a second one for "between"), its unit, and an X to remove it.</summary>
    private sealed class RuleRow
    {
        private readonly TextBlock _fieldText = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _operatorText = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _and = new() { Text = "and", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        private readonly TextBlock _suffix = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

        public RuleRow(SmartRule rule)
        {
            Rule = rule;
            FieldButton = MenuButton(_fieldText, "Rule: what it looks at");
            OperatorButton = MenuButton(_operatorText, "Rule: how it compares");
            Value = ValueBox("Rule: value");
            Value2 = ValueBox("Rule: second value");
            Value.Text = rule.Value;
            Value2.Text = rule.Value2;
            _and.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            _suffix.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            RemoveButton = new Button { Content = "", ToolTip = "Remove this rule", VerticalAlignment = VerticalAlignment.Center };
            RemoveButton.SetResourceReference(StyleProperty, "SmallIconButtonStyle");
            AutomationProperties.SetName(RemoveButton, "Remove this rule");

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var part in new UIElement[] { FieldButton, OperatorButton, Value, _and, Value2, _suffix })
            {
                panel.Children.Add(part);
            }

            Root = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            DockPanel.SetDock(RemoveButton, Dock.Right);
            Root.Children.Add(RemoveButton);
            Root.Children.Add(panel);
        }

        public SmartRule Rule { get; }

        public DockPanel Root { get; }

        public Button FieldButton { get; }

        public Button OperatorButton { get; }

        public TextBox Value { get; }

        public TextBox Value2 { get; }

        public Button RemoveButton { get; }

        /// <summary>Shows the rule as it is now (texts, which boxes, the unit, the hint).</summary>
        public void Show()
        {
            var field = Rule.Field;
            var kind = SmartPlaylistEngine.KindOf(field);
            _fieldText.Text = SmartRuleText.Field(field);
            _operatorText.Text = SmartRuleText.Operator(field, Rule.Operator);
            var needsValue = SmartPlaylistEngine.NeedsValue(Rule);
            var between = SmartPlaylistEngine.NeedsSecondValue(Rule);
            var width = kind is SmartPlaylistEngine.FieldKind.Text ? 180 : kind is SmartPlaylistEngine.FieldKind.FileType or SmartPlaylistEngine.FieldKind.Length ? 80 : 64;
            Value.Width = between ? Math.Min(width, 80) : width;
            Value2.Width = Value.Width;
            Value.Visibility = needsValue ? Visibility.Visible : Visibility.Collapsed;
            Value2.Visibility = _and.Visibility = between ? Visibility.Visible : Visibility.Collapsed;
            Value.Tag = SmartRuleText.Hint(field);
            Value2.Tag = field switch { SmartField.Year => "2009", SmartField.Length => "6:00", _ => SmartRuleText.Hint(field) };
            _suffix.Text = SmartRuleText.Suffix(field);
            _suffix.Visibility = needsValue && _suffix.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Value.ToolTip = SmartRuleText.Problem(field);
            Value2.ToolTip = SmartRuleText.Problem(field);
        }

        /// <summary>Red edges on values that can't be used (once Create/Save was pressed; or a value typed that can't be).</summary>
        public void Mark(bool tried)
        {
            PlaylistWindow.Mark(Value, Value.Visibility != Visibility.Visible || SmartPlaylistEngine.ValueOk(Rule, Rule.Value) || (!tried && Rule.Value.Trim().Length == 0));
            PlaylistWindow.Mark(Value2, Value2.Visibility != Visibility.Visible || SmartPlaylistEngine.ValueOk(Rule, Rule.Value2) || (!tried && Rule.Value2.Trim().Length == 0));
        }

        private static Button MenuButton(TextBlock text, string name)
        {
            var chevron = new TextBlock { Text = "", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
            chevron.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            var button = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, chevron } },
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 13,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            AutomationProperties.SetName(button, name);
            return button;
        }

        private static TextBox ValueBox(string name)
        {
            var box = new TextBox { Height = 30, MaxLength = 100, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            box.SetResourceReference(StyleProperty, "FieldBoxStyle");
            AutomationProperties.SetName(box, name);
            return box;
        }
    }
}
