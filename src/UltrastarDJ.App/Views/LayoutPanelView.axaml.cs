using Avalonia.Controls;
using Avalonia.Interactivity;

namespace UltrastarDJ.App.Views;

public sealed partial class LayoutPanelView : UserControl
{
    public LayoutPanelView() => InitializeComponent();

    // The language list's ×: a click outside or Esc closes it too.
    private void OnCloseLanguages(object? sender, RoutedEventArgs e) => LanguageField.Flyout?.Hide();
}
