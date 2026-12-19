using System.Windows;
using System.Windows.Controls;

namespace ADHDWindows.App.Design;

/// <summary>Вкладка в списке слева: значок, название и, если с неё начинается группа, заголовок группы.</summary>
public sealed class SideTab : TabItem
{
    public static readonly DependencyProperty GroupProperty = DependencyProperty.Register(
        nameof(Group), typeof(string), typeof(SideTab), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(SideTab), new FrameworkPropertyMetadata(null));

    public SideTab() => SetResourceReference(StyleProperty, typeof(SideTab));

    public string? Group
    {
        get => (string?)GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}
