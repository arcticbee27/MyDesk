using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MyDesk;

internal sealed record DrawingText(Guid Id, string Text, double FontSize, Color Color, Point Position, double Angle, double Scale);

public partial class DrawingTextDialog : Window
{
    private readonly DrawingText _original;
    internal DrawingText? Result { get; private set; }

    internal DrawingTextDialog(Window owner, DrawingText label)
    {
        InitializeComponent();
        Owner = owner;
        _original = label;
        LabelInput.Text = label.Text;
        SizeInput.Text = label.FontSize.ToString("0.##", CultureInfo.CurrentCulture);
        AngleInput.Text = label.Angle.ToString("0.##", CultureInfo.CurrentCulture);
        ScaleInput.Text = (label.Scale * 100).ToString("0.##", CultureInfo.CurrentCulture);
        TextColor.SelectedItem = TextColor.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => (Color)ColorConverter.ConvertFromString((string)item.Tag) == label.Color);
        if (TextColor.SelectedIndex < 0)
            TextColor.SelectedIndex = 0;
        Loaded += (_, _) => LabelInput.Focus();
    }

    private void SaveText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LabelInput.Text) ||
            !ReadNumber(SizeInput.Text, 8, 96, out double size) ||
            !ReadNumber(AngleInput.Text, -360, 360, out double angle) ||
            !ReadNumber(ScaleInput.Text, 25, 300, out double scale))
        {
            ValidationText.Text = "请输入文字，字号 8–96，旋转角度 −360 至 360，缩放 25%–300%。";
            return;
        }

        var color = (Color)ColorConverter.ConvertFromString((string)((ComboBoxItem)TextColor.SelectedItem).Tag);
        Result = _original with { Text = LabelInput.Text, FontSize = size, Color = color, Angle = angle, Scale = scale / 100 };
        DialogResult = true;
    }

    private static bool ReadNumber(string value, double minimum, double maximum, out double result) =>
        double.TryParse(value, out result) && result >= minimum && result <= maximum;
}
