using System.Windows;

namespace SpektraLab.App.Controls;

/// <summary>
/// Attached placeholder string rendered inside <see cref="System.Windows.Controls.TextBox"/>
/// when <see cref="System.Windows.Controls.TextBox.Text"/> is empty, supporting <c>{loc:Loc}</c>.
/// </summary>
public static class TextBoxPlaceholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text",
        typeof(string),
        typeof(TextBoxPlaceholder),
        new FrameworkPropertyMetadata(string.Empty));

    public static string GetText(DependencyObject obj) => (string)obj.GetValue(TextProperty);
    public static void SetText(DependencyObject obj, string value) => obj.SetValue(TextProperty, value);
}
