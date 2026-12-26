using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using NeonPlay.Services;

namespace NeonPlay.UI;

public partial class ExternalProgramDialog : Window
{
    private readonly bool _isFrench;
    private readonly bool _privacyShield;
    public ExternalProgramEntry? ResultEntry { get; private set; }

    public ExternalProgramDialog(bool isFrench, bool privacyShield)
    {
        InitializeComponent();
        _isFrench = isFrench;
        _privacyShield = privacyShield;

        if (!_isFrench)
        {
            TxtDialogTitle.Text = "Launch Non-Steam Game / Emulator";
            TxtDialogDesc.Text = "Steam launches this .exe via a temporary shortcut: guests hear full game audio and use virtual gamepads without cluttering your Steam library.";
            LblPath.Text = "Program file (.exe)";
            BtnBrowse.Content = "Browse...";
            LblName.Text = "Display name";
            LblArgs.Text = "Launch options (optional)";
            BtnCancel.Content = "Cancel";
            BtnLaunch.Content = "Start via Steam";
        }

        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyModernDarkWindowFrame(hwnd);
        Win32Interop.ApplyWindowCaptureShield(hwnd, _privacyShield);
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = _isFrench ? "Programmes (*.exe)|*.exe|Tous les fichiers (*.*)|*.*" : "Executables (*.exe)|*.exe|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            BoxPath.Text = dlg.FileName;
            if (string.IsNullOrWhiteSpace(BoxName.Text))
                BoxName.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private void OnPathChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(BoxName.Text) && File.Exists(BoxPath.Text.Trim('"')))
        {
            BoxName.Text = Path.GetFileNameWithoutExtension(BoxPath.Text.Trim('"'));
        }
    }

    private void OnLaunchClick(object sender, RoutedEventArgs e)
    {
        string path = BoxPath.Text.Trim().Trim('"');
        if (!File.Exists(path))
        {
            BtnBrowse.Focus();
            return;
        }
        string name = string.IsNullOrWhiteSpace(BoxName.Text)
            ? Path.GetFileNameWithoutExtension(path)
            : BoxName.Text.Trim();

        ResultEntry = new ExternalProgramEntry(
            name,
            path,
            BoxArgs.Text.Trim(),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
