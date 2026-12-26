using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Media3D;

namespace Silo.Clipboarding;

/// <summary>
///     Works out what Copy, Cut and Paste mean where the person is: from the element that has the focus up through its
///     parents, the first object that is <see cref="ICopyable" /> is what is copied, and every <see cref="IPastable" /> on the
///     way (the focused one first) is offered the paste in turn. An element, or the object it shows (its DataContext), counts;
///     a control that knows better says so with <see cref="IClipboardSurface" />.
/// </summary>
public static class ClipboardFocus
{
    /// <summary>The hosted native window the key being handled now was pressed in; null between keys and for other keys.</summary>
    private static System.Windows.Interop.HwndHost? _keyHost;

    private static bool _watching;

    /// <summary>Starts noting which keys are pressed in a hosted native window (see <see cref="Resolve" />), in every window.</summary>
    public static void WatchKeys()
    {
        if (_watching) return;
        _watching = true;

        // the window sees a key first (it tunnels down from there); forgotten once the key has been handled
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent,
                                          new KeyEventHandler((_, e) =>
                                                              {
                                                                  _keyHost = e.OriginalSource as System.Windows.Interop.HwndHost;
                                                                  if (_keyHost is not null)
                                                                      Dispatcher.CurrentDispatcher.BeginInvoke(() => _keyHost = null, DispatcherPriority.Background);
                                                              }), true);
    }

    public static ClipboardContext Resolve(DependencyObject? from)
    {
        IReadOnlyList<ICopyable> selection = [];
        var                      targets   = new List<IPastable>();
        var                      seen      = new HashSet<DependencyObject>();

        // A hosted native window (the WebView2 of the diagram editor and the browser panes) has the keyboard and its own
        // clipboard: Ctrl+C / X / V belong to it. The WebView2 hands those keys to WPF before the page sees them and drops them
        // when WPF handles them, so claiming them here for whatever is around it would take copy and paste away from the page.
        // WPF tries the key's command again at every parent as the key bubbles, so the parents of that window decline too.
        if (from is System.Windows.Interop.HwndHost) return new ClipboardContext(selection, targets);
        if (_keyHost is { } host && from is Visual v && host.IsDescendantOf(v)) return new ClipboardContext(selection, targets);

        void AddTarget(IPastable p)
        {
            if (!targets.Any(t => ReferenceEquals(t, p))) targets.Add(p);
        }

        for (var d = from; d is not null && seen.Add(d); d = Parent(d))
        {
            foreach (var owner in Owners(d))
            {
                if (owner is IClipboardSurface surface)
                {
                    var c = surface.GetClipboardContext();
                    if (selection.Count == 0) selection = c.Selection;
                    foreach (var t in c.Targets) AddTarget(t);
                    continue;
                }

                if (selection.Count == 0 && owner is ICopyable copyable) selection = [copyable];
                if (owner is IPastable pastable) AddTarget(pastable);
            }
        }

        return new ClipboardContext(selection, targets);
    }

    private static IEnumerable<object> Owners(DependencyObject d)
    {
        yield return d;

        object? context = d switch
                          {
                              FrameworkElement fe        => fe.DataContext,
                              FrameworkContentElement fc => fc.DataContext,
                              _                          => null
                          };
        if (context is not null) yield return context;
    }

    private static DependencyObject? Parent(DependencyObject d)
    {
        return d is Visual or Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
    }
}
