using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Serilog;
using Silo.Design;

namespace Silo.Settings;

/// <summary>What kind of value a branding customization holds, and so how it is edited.</summary>
public enum BrandingKind
{
    /// <summary>A line of text.</summary>
    Text,

    /// <summary>An icon: a key of the app's icons, or a picture file.</summary>
    Icon,

    /// <summary>On or off.</summary>
    Toggle,

    /// <summary>One of a few named choices.</summary>
    Choice
}

/// <summary>One customization on Settings ▸ Silo Settings ▸ Branding.</summary>
/// <param name="Key">What it is stored under (<c>Application.Name</c>).</param>
/// <param name="Label">What it is called on screen.</param>
/// <param name="Kind">How it is edited.</param>
/// <param name="About">What it changes.</param>
/// <param name="Choices">For <see cref="BrandingKind.Choice" />: the values that can be chosen.</param>
public sealed record BrandingKey(string Key, string Label, BrandingKind Kind, string About, IReadOnlyList<string>? Choices = null);

/// <summary>
///     Applies the active Silo's branding (Settings ▸ Silo Settings ▸ Branding) to the app: its name in the title bar and
///     the dialogs, the window's icon, the taskbar identity, where the window opens, and whether the Silo reloads when its
///     file changes. Called when the active Silo changes and whenever a customization is changed.
/// </summary>
public static class SiloBranding
{
    public const string Name           = "Application.Name";
    public const string Icon           = "Application.Icon";
    public const string ShortName      = "Application.ShortName";
    public const string UserKey        = "Application.UserKey";
    public const string AutoReload     = "Application.AutoReload";
    public const string WindowPosition = "Application.WindowPosition";
    public const string WindowState    = "Application.WindowState";

    /// <summary>The value meaning "the app's own".</summary>
    public const string Default = "(default)";

    public static IReadOnlyList<BrandingKey> Keys { get; } =
    [
        new(Name, "Name", BrandingKind.Text, "The application's name: shown in dialogs, and in the title bar unless a short name is set."),
        new(Icon, "Icon", BrandingKind.Icon, "The icon of the main window (title bar, taskbar and Alt+Tab)."),
        new(ShortName, "Short name", BrandingKind.Text, "A shorter name for the title bar (\"Document - Short name\")."),
        new(UserKey, "Taskbar identity", BrandingKind.Text,
            "The taskbar identity (AppUserModelID), such as Contoso.Inventory: windows with their own identity get their own taskbar button. " +
            "Letters, digits and dots, at most 128 characters."),
        new(AutoReload, "Reload when changed", BrandingKind.Toggle,
            "Reload the Silo when another program changes its file (only while it has no unsaved changes)."),
        new(WindowPosition, "Window position", BrandingKind.Choice, "Where the main window is put when the Silo opens.",
            ["Remembered", "Centered", "Left half", "Right half"]),
        new(WindowState, "Window state", BrandingKind.Choice, "Whether the main window opens normal, maximized or minimized.",
            ["Remembered", "Normal", "Maximized", "Minimized"])
    ];

    /// <summary>The customization stored under <paramref name="key" />, or null.</summary>
    public static BrandingKey? Find(string key) => Keys.FirstOrDefault(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value the active Silo sets for <paramref name="key" />; null when it keeps the app's own.</summary>
    public static string? Value(string key)
    {
        return SiloSettings.Branding.Load().Values.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) && v != Default ? v.Trim() : null;
    }

    /// <summary>Whether <paramref name="text" /> is on for a <see cref="BrandingKind.Toggle" />.</summary>
    public static bool IsOn(string? text) => text is not null && (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1" ||
                                                                  text.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                                                                  text.Equals("on", StringComparison.OrdinalIgnoreCase));

    /// <summary>Raised (on the UI thread) after the branding was applied, so windows can show the new name and icon.</summary>
    public static event EventHandler? Applied;

    /// <summary>Takes the active Silo's branding into <see cref="AppIdentity.Branding" /> and tells the windows.</summary>
    public static void Apply()
    {
        var branding = AppIdentity.Branding;
        try
        {
            branding.AppName   = Value(Name);
            branding.ShortName = Value(ShortName);
            branding.AppIcon   = IconRef.Parse(Value(Icon));
            branding.UserKey   = Value(UserKey);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The Silo's branding could not be read");
            branding.AppName = branding.ShortName = branding.UserKey = null;
            branding.AppIcon = null;
        }

        Applied?.Invoke(null, EventArgs.Empty);
    }

    // ---- what the main window does with it ------------------------------------------------------------------------

    /// <summary>The window icon of <see cref="AppIdentity.AppIcon" />: the picture, or the icon's geometry drawn in the accent colour.</summary>
    public static ImageSource? WindowIcon(IconRef? icon)
    {
        if (icon is null) return null;

        try
        {
            if (IconResolver.ImageOf(icon) is { } picture) return picture;
            if (IconResolver.GeometryOf(icon) is { } geometry)
            {
                var brush = App.Require<IAppIdentity>().AccentColor;
                var image = new DrawingImage(new GeometryDrawing(brush, null, geometry));
                image.Freeze();
                return image;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The branded icon {icon} could not be drawn", icon);
        }

        return null;
    }

    /// <summary>Puts <paramref name="window" /> where the Silo's branding says (nothing when it says nothing).</summary>
    public static void PlaceWindow(Window window)
    {
        string? state    = Value(WindowState);
        string? position = Value(WindowPosition);

        if (position is not null and not "Remembered")
        {
            var area = SystemParameters.WorkArea;
            window.WindowState = System.Windows.WindowState.Normal;
            switch (position)
            {
                case "Centered":
                    window.Left = area.Left + (area.Width  - window.Width)  / 2;
                    window.Top  = area.Top  + (area.Height - window.Height) / 2;
                    break;
                case "Left half":
                case "Right half":
                    window.Width  = area.Width / 2;
                    window.Height = area.Height;
                    window.Top    = area.Top;
                    window.Left   = position == "Left half" ? area.Left : area.Left + area.Width / 2;
                    break;
            }
        }

        if (state is not null && Enum.TryParse<System.Windows.WindowState>(state, out var s)) window.WindowState = s;
    }

    /// <summary>Gives <paramref name="window" /> its own taskbar identity (AppUserModelID), or takes it away (null).</summary>
    public static void SetTaskbarIdentity(Window window, string? id)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return;

            var key   = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            var value = new PropVariant();
            if (!string.IsNullOrWhiteSpace(id))
            {
                value.vt = 31; // VT_LPWSTR
                value.p  = Marshal.StringToCoTaskMemUni(id);
            }

            try
            {
                store.SetValue(ref key, ref value);
                store.Commit();
            }
            finally
            {
                if (value.p != IntPtr.Zero) Marshal.FreeCoTaskMem(value.p);
                Marshal.ReleaseComObject(store);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The taskbar identity {id} could not be set", id);
        }
    }

    /// <summary>Whether <paramref name="id" /> can be a taskbar identity (an AppUserModelID).</summary>
    public static bool IsValidUserKey(string id) =>
        id.Length is > 0 and <= 128 && !id.Contains(' ') && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid   = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
}

/// <summary>
///     Application.AutoReload: watches the active Silo's file and, when another program changes it while the Silo has no
///     unsaved changes, opens it again.
/// </summary>
public static class SiloAutoReload
{
    private static FileSystemWatcher?           _watcher;
    private static Model.OpenSilo?              _silo;
    private static DateTime                     _known;
    private static System.Windows.Threading.DispatcherTimer? _debounce;

    /// <summary>Watches <paramref name="silo" />'s file when its branding asks for it; stops watching otherwise.</summary>
    public static void Follow(Model.OpenSilo? silo)
    {
        Stop();
        if (silo?.FilePath is not { } path || !File.Exists(path) || !SiloBranding.IsOn(SiloBranding.Value(SiloBranding.AutoReload))) return;

        _silo  = silo;
        _known = File.GetLastWriteTimeUtc(path);
        silo.StateChanged += OnState;

        _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
                   {
                       NotifyFilter        = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                       EnableRaisingEvents = true
                   };
        _watcher.Changed += OnFileEvent;
        _watcher.Renamed += OnFileEvent;
        _watcher.Created += OnFileEvent;
    }

    private static void Stop()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        if (_silo is not null) _silo.StateChanged -= OnState;
        _silo = null;
        _debounce?.Stop();
    }

    // a save of our own is followed by the Silo turning clean: what is on disk then is ours
    private static void OnState(object? sender, EventArgs e)
    {
        if (_silo is { IsDirty: false, FilePath: { } path } && File.Exists(path)) _known = File.GetLastWriteTimeUtc(path);
    }

    private static void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                                                               {
                                                                   _debounce ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                                                                   _debounce.Stop();
                                                                   _debounce.Tick -= OnSettled;
                                                                   _debounce.Tick += OnSettled;
                                                                   _debounce.Start();
                                                               }));
    }

    private static void OnSettled(object? sender, EventArgs e)
    {
        _debounce?.Stop();
        if (_silo is not { FilePath: { } path } silo || silo.IsClosing || !File.Exists(path)) return;

        var now = File.GetLastWriteTimeUtc(path);
        if (now == _known) return;

        if (silo.IsDirty)
        {
            App.Status($"{silo.Name} was changed by another program; it was not reloaded because it has unsaved changes.");
            return;
        }

        _known = now;
        App.Status($"{silo.Name} was changed by another program: reloading it.");
        try
        {
            Scripting.SiloApi.Instance.Reload(silo);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reloading {path} after it changed failed", path);
            App.Status("The Silo could not be reloaded: " + ex.Message);
        }
    }
}
