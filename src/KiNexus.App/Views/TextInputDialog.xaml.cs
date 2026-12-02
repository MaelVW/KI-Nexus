using System.Windows;
using System.Windows.Media;

namespace KiNexus.App.Views;

public partial class TextInputDialog : Window
{
    public TextInputDialog(string title, string prompt, string initialValue)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        PromptText.Text = prompt;
        InputBox.Text = initialValue;
        InputBox.SelectAll();
        SourceInitialized += (_, _) => NativeWindow.ApplyDarkFrame(this, (Color)FindResource("Color.Border"));
        Loaded += (_, _) => InputBox.Focus();
    }

    public string InputText => InputBox.Text;

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
