using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NeonPlay.Services;

namespace NeonPlay.UI;

public partial class HudToastWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private bool _shieldEnabled = true;

    public HudToastWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.4) };
        _hideTimer.Tick += (_, _) => FadeOut();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.MakeOverlayClickThrough(hwnd);
        Win32Interop.ApplyWindowCaptureShield(hwnd, _shieldEnabled);
    }

    public void ShowToast(string title, string subtitle, Color accentColor, bool privacyShield, string? brandHeader = null)
    {
        _shieldEnabled = privacyShield;
        if (!string.IsNullOrWhiteSpace(brandHeader))
            TxtBrandHeader.Text = brandHeader;
        TxtTitle.Text = title;
        TxtSubtitle.Text = subtitle;
        AccentStrip.Background = new SolidColorBrush(accentColor);

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 18;

        if (!IsVisible) Show();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Win32Interop.ApplyWindowCaptureShield(hwnd, _shieldEnabled);

        _hideTimer.Stop();
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        BeginAnimation(OpacityProperty, fadeIn);
        _hideTimer.Start();
    }

    private void FadeOut()
    {
        _hideTimer.Stop();
        var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(260));
        anim.Completed += (_, _) => Hide();
        BeginAnimation(OpacityProperty, anim);
    }
}
