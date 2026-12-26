using System.Windows.Input;
using System.Windows.Media;

namespace Silo.Silx;

/// <summary>
///     The window a Silx experience is shown in, in one of three shapes (<see cref="SilxExperienceKind" />):
///     <list type="bullet">
///         <item><b>Lightbox</b>: a borderless box centred over a dimmed screen; Escape or a click on the dimmed part closes it.</item>
///         <item><b>Window</b>: an ordinary resizable window.</item>
///         <item><b>Fullscreen</b>: the whole screen, borderless; F11 switches between that and a window.</item>
///     </list>
///     Alt+F4 always closes. Entry code can show any WPF content in one (<see cref="SilxContext.Show" />).
/// </summary>
public sealed class SilxWindow : Window
{
    private readonly Window? _backdrop;
    private readonly bool    _escapeCloses;
    private          bool    _fullscreen;
    private          Rect    _restoreBounds;

    public SilxWindow(UIElement content, SilxExperienceKind kind, string title, double width, double height, Brush background, bool escapeCloses = true)
    {
        Kind          = kind == SilxExperienceKind.None ? SilxExperienceKind.Window : kind;
        Title         = title;
        Content       = content;
        Background    = background;
        _escapeCloses = escapeCloses;
        Width         = width;
        Height        = height;

        switch (Kind)
        {
            case SilxExperienceKind.Lightbox:
                WindowStyle           = WindowStyle.None;
                ResizeMode            = ResizeMode.NoResize;
                ShowInTaskbar         = true;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                BorderThickness       = new Thickness(1);
                BorderBrush           = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
                _backdrop             = MakeBackdrop();
                break;

            case SilxExperienceKind.Fullscreen:
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Loaded += (_, _) => SetFullscreen(true);
                break;

            default:
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                break;
        }

        PreviewKeyDown += OnPreviewKeyDown;
        Closed         += (_, _) => _backdrop?.Close();
    }

    public SilxExperienceKind Kind { get; }

    public bool IsFullscreen => _fullscreen;

    public new void Show()
    {
        if (_backdrop is not null)
        {
            _backdrop.Show();
            Owner = _backdrop;
        }

        base.Show();
        Activate();
    }

    /// <summary>Covers the screen (borderless, over the taskbar), or goes back to an ordinary window.</summary>
    public void SetFullscreen(bool on)
    {
        if (Kind == SilxExperienceKind.Lightbox || on == _fullscreen) return;

        _fullscreen = on;
        if (on)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            WindowState    = WindowState.Normal; // a maximized window must be restored first, or the borderless one keeps its frame
            WindowStyle    = WindowStyle.None;
            ResizeMode     = ResizeMode.NoResize;
            WindowState    = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode  = ResizeMode.CanResize;
            if (!_restoreBounds.IsEmpty && _restoreBounds.Width > 0)
            {
                Left   = _restoreBounds.Left;
                Top    = _restoreBounds.Top;
                Width  = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 && Kind != SilxExperienceKind.Lightbox)
        {
            SetFullscreen(!_fullscreen);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _escapeCloses)
        {
            Close();
            e.Handled = true;
        }
    }

    /// <summary>The dimmed screen behind a lightbox; a click on it closes the lightbox.</summary>
    private Window MakeBackdrop()
    {
        var backdrop = new Window
                       {
                           WindowStyle        = WindowStyle.None,
                           AllowsTransparency = true,
                           Background         = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                           ShowInTaskbar      = false,
                           ResizeMode         = ResizeMode.NoResize,
                           Left               = SystemParameters.VirtualScreenLeft,
                           Top                = SystemParameters.VirtualScreenTop,
                           Width              = SystemParameters.VirtualScreenWidth,
                           Height             = SystemParameters.VirtualScreenHeight,
                           Title              = Title
                       };
        backdrop.MouseLeftButtonDown += (_, _) => Close();
        backdrop.KeyDown += (_, e) =>
                            {
                                if (e.Key == Key.Escape) Close();
                            };
        return backdrop;
    }

    /// <summary>A brush from colour text ("#000", "black"); black when it does not parse.</summary>
    public static Brush BrushOf(string? colour)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(colour) && ColorConverter.ConvertFromString(colour) is Color c) return new SolidColorBrush(c);
        }
        catch (FormatException)
        {
            // not a colour
        }

        return Brushes.Black;
    }
}
