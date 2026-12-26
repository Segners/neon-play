using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeonPlay.Services;

namespace NeonPlay.UI;

public partial class QrCodeModalWindow : Window
{
    private readonly string _url;
    private readonly bool _isFrench;
    private readonly bool _privacyShield;
    private readonly Func<bool>? _isStillValid;
    private readonly BitmapSource _qrBitmap;
    private readonly DispatcherTimer _checkTimer;

    public QrCodeModalWindow(string url, bool isFrench, bool privacyShield, Func<bool>? isStillValid = null)
    {
        InitializeComponent();
        _url = url;
        _isFrench = isFrench;
        _privacyShield = privacyShield;
        _isStillValid = isStillValid;

        if (!_isFrench)
        {
            TxtHeader.Text = "Guest Pass · QR Code";
            TxtHint.Text = "Scan with any phone or tablet camera to join immediately via the free Steam Link app (no Steam account required).";
            BtnCopy.Content = "Copy Link";
            BtnSavePng.Content = "Save PNG";
        }

        TxtUrl.Text = url;
        _qrBitmap = QrCodeGenerator.RenderBitmap(url, pixelsPerModule: 8, quietZoneModules: 3);
        ImgQr.Source = _qrBitmap;

        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _checkTimer.Tick += (_, _) =>
        {
            if (_isStillValid != null && !_isStillValid())
                Close();
        };
        _checkTimer.Start();
        Closed += (_, _) => _checkTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyModernDarkWindowFrame(hwnd);
        Win32Interop.ApplyWindowCaptureShield(hwnd, _privacyShield);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_url);
            BtnCopy.Content = _isFrench ? "Lien copié" : "Copied";
        }
        catch { }
    }

    private void OnSavePngClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG Image (*.png)|*.png",
            FileName = "NeonPlay-Invite-QR.png"
        };
        if (dlg.ShowDialog(this) == true)
        {
            QrCodeGenerator.SavePng(_qrBitmap, dlg.FileName);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
