using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocScanTara.Core;

namespace DocScanTara.Views;

/// <summary>
/// حقل متعدد القيم (أكثر من اسم، أكثر من مرفق): تكتب القيمة وتضغط Enter أو +،
/// وتنضاف كبطاقة صغيرة تكدر تحذفها بـ ✕. مثل زر &gt;&gt; بـ DocuWare.
/// </summary>
public sealed class MultiValueBox : UserControl
{
    readonly ComboBox _input;
    readonly WrapPanel _chips;
    readonly List<string> _values = new();

    public ObservableCollection<string> Suggestions { get; }

    public MultiValueBox(IEnumerable<string> suggestions)
    {
        Suggestions = new ObservableCollection<string>(suggestions);
        _input = new ComboBox
        {
            IsEditable = true,
            IsTextSearchEnabled = true,
            StaysOpenOnEdit = true,
            ItemsSource = Suggestions,
            Margin = new Thickness(0),
            ToolTip = "اكتب واضغط Enter حتى تضيف أكثر من قيمة",
        };
        var add = new Button
        {
            Content = "+",
            ToolTip = "إضافة (Enter)",
            Margin = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(10, 0, 10, 0),
            FontWeight = FontWeights.Bold,
        };
        add.Click += (_, _) => { AddPending(); FocusInput(); };

        var row = new DockPanel();
        DockPanel.SetDock(add, Dock.Right);
        row.Children.Add(add);
        row.Children.Add(_input);

        _chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var root = new StackPanel();
        root.Children.Add(row);
        root.Children.Add(_chips);
        Content = root;
    }

    public bool HasPending => !string.IsNullOrWhiteSpace(_input.Text);

    public void FocusInput() => _input.Focus();

    public void AddPending()
    {
        foreach (var v in FieldDefinition.SplitMulti(_input.Text))
            if (!_values.Contains(v)) _values.Add(v);
        _input.Text = "";
        Render();
    }

    /// <summary>القيم مجموعة بفاصل "؛".</summary>
    public string Value
    {
        get => string.Join(FieldDefinition.MultiSeparator, _values);
        set
        {
            _values.Clear();
            _values.AddRange(FieldDefinition.SplitMulti(value));
            _input.Text = "";
            Render();
        }
    }

    public IReadOnlyList<string> Values => _values;

    void Render()
    {
        _chips.Children.Clear();
        foreach (var v in _values)
        {
            var text = new TextBlock { Text = v, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Primary") };
            var remove = new Button
            {
                Content = "✕",
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(4, 0, 0, 0),
                MinHeight = 0,
                FontSize = 10,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = "حذف",
                Focusable = false,
            };
            var value = v;
            remove.Click += (_, _) => { _values.Remove(value); Render(); };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(text);
            sp.Children.Add(remove);
            _chips.Children.Add(new Border
            {
                Child = sp,
                Background = (Brush)FindResource("AccentSoft"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 1, 2, 1),
                Margin = new Thickness(0, 3, 4, 0),
            });
        }
    }
}
