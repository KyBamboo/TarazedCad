using System.Runtime.InteropServices.JavaScript;
using TarazedCad.Platform;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Viewport;

namespace TarazedCad.Web;

// Fingers. The interface knows a mouse: a position, three buttons, a wheel. The page sends every finger that
// touches the canvas (Touch, below), and what the fingers do is turned into mouse input here, where it is known
// what lies under them:
//
//   a tap                          a left click where it landed (two taps close together: a double click)
//   a finger held still (0.5 s)    a right click: the context menu
//   one finger dragged
//     over the bare 3D view        turns the view about the point under the finger (the right button's drag);
//                                  in a sketch, on a handle, or while a navigation tool of the bar is on, it is
//                                  the left button's drag instead (move a point, pull a handle, use the tool)
//     anywhere else                the left button's drag if something there takes the press (a slider, a
//                                  splitter, a scroll bar, a number, a button); otherwise it scrolls what is
//                                  under the finger, as a wheel would
//   two fingers
//     over the 3D view             moving them slides the view (the middle button's drag), bringing them
//                                  together or apart zooms about the point between them (the wheel), both at once
//     anywhere else                scrolls what is under them
//
// Nothing is pressed when a finger lands: the pointer is moved there, a frame is drawn, and the viewport says what
// it found under it (View3DEditor.PointerOn). The choice is made once the finger has moved ten pixels, or lifted,
// or stayed put for half a second.
public static partial class WebHost
{
    private enum TouchMode
    {
        /// <summary>No finger is down.</summary>
        None,
        /// <summary>One finger is down and has not said yet what it is doing.</summary>
        Pending,
        /// <summary>The left button was pressed at the finger's start, to see whether something there takes it.</summary>
        Press,
        LeftDrag, Orbit, Scroll, TwoView, TwoScroll,
        /// <summary>The gesture is over; fingers still down are waited out.</summary>
        Done,
    }

    /// <summary>How far (CSS pixels) a finger may wander and still be a tap or a hold.</summary>
    private const double TouchSlop = 10;
    /// <summary>Two taps this close (seconds, CSS pixels) are a double click, at the first tap's place.</summary>
    private const double DoubleTapSeconds = 0.4, DoubleTapDistance = 32;
    /// <summary>Toolkit pixels a wheel notch scrolls a panel (Ui's scroll areas), and the zoom of one notch in the 3D view.</summary>
    private const double NotchPixels = 40, NotchZoom = 0.85;

    private static TouchMode _touch;
    /// <summary>The fingers down, by the browser's pointer id, where they are now (CSS pixels); the first two count.</summary>
    private static readonly List<(int Id, double X, double Y)> Fingers = new();
    /// <summary>Where the gesture began and where the pointer was last sent.</summary>
    private static double _startX, _startY, _sentX, _sentY;
    /// <summary>The distance between two fingers when last looked at.</summary>
    private static double _spread;
    /// <summary>Counts single-finger gestures, so that a hold's timer knows whether its finger is still the one down.</summary>
    private static int _touchSerial;
    /// <summary>The pointer was moved under the finger and a frame has been drawn since: PointerOn is this finger's.</summary>
    private static bool _probed;
    /// <summary>Events queued and applied so far, and the count that must be applied before the probe counts.</summary>
    private static long _queued, _applied, _probeAt;
    private static double _lastTapTime = -10, _lastTapX, _lastTapY;

    /// <summary>
    /// A finger on the canvas. kind: 0 down, 1 moved, 2 lifted, 3 taken away by the browser. Positions are CSS
    /// pixels from the canvas's top left. Returns, for a finger that starts a gesture, the number to give back to
    /// <see cref="TouchHeld"/> half a second later; otherwise 0.
    /// </summary>
    [JSExport]
    internal static int Touch(int kind, int id, double x, double y)
    {
        if (_view3d == null || _ui == null) return 0;
        int at = Fingers.FindIndex(f => f.Id == id);
        switch (kind)
        {
            case 0:
                if (at >= 0) Fingers[at] = (id, x, y); else Fingers.Add((id, x, y));
                if (Fingers.Count == 1 && _touch == TouchMode.None)
                {
                    _touch = TouchMode.Pending;
                    _startX = _sentX = x; _startY = _sentY = y;
                    // The pointer goes under the finger, and the next frame shows what is there.
                    MoveTo(x, y);
                    _probed = false; _probeAt = _queued;
                    return ++_touchSerial;
                }
                if (Fingers.Count == 2) SecondFinger();
                return 0;
            case 1:
                if (at < 0) return 0;
                Fingers[at] = (id, x, y);
                if (at < 2) Moved();
                return 0;
            default:
                if (at < 0) return 0;
                Fingers[at] = (id, x, y);
                Lifted(at, cancelled: kind == 3);
                Fingers.RemoveAt(at);
                if (Fingers.Count == 0) _touch = TouchMode.None;
                return 0;
        }
    }

    /// <summary>Half a second after a finger came down: if it is still there and has not moved, it is a right click.</summary>
    [JSExport]
    internal static void TouchHeld(int serial)
    {
        if (_touch != TouchMode.Pending || serial != _touchSerial || Fingers.Count != 1) return;
        Button(true, MouseButton.Right, _startX, _startY);
        Button(false, MouseButton.Right, _startX, _startY);
        _touch = TouchMode.Done;
    }

    /// <summary>Called at the end of every frame: a finger waiting for the frame that shows what is under it may go on.</summary>
    private static void TouchAfterFrame()
    {
        if (_touch is not (TouchMode.Pending or TouchMode.Press) || _probed || _applied < _probeAt) return;
        _probed = true;
        Moved();
    }

    private static double K => _pixelRatio / Scale();          // toolkit pixels in a CSS pixel

    private static void Moved()
    {
        if (Fingers.Count == 0) return;
        var (_, x, y) = Fingers[0];
        switch (_touch)
        {
            case TouchMode.Pending:
            {
                double dx = x - _startX, dy = y - _startY;
                if (dx * dx + dy * dy < TouchSlop * TouchSlop || !_probed) return;
                var on = _view3d!.PointerOn;
                bool sketching = _wb?.Session.ActiveSketch != null;
                if (on == View3DEditor.PointerPlace.View && !sketching)
                {
                    _touch = TouchMode.Orbit;
                    Button(true, MouseButton.Right, _startX, _startY);
                    MoveTo(x, y);
                }
                else if (on != View3DEditor.PointerPlace.Elsewhere)
                {
                    _touch = TouchMode.LeftDrag;
                    Button(true, MouseButton.Left, _startX, _startY);
                    MoveTo(x, y);
                }
                else if (_ui!.IsEditingText)
                {
                    // A text field has the keyboard, and a press anywhere else would take it away, as a click
                    // does. A finger that only means to scroll (the Console's output above its input line) must
                    // not do that: while a field is being typed in, a drag on a panel scrolls, as a wheel would.
                    // (To drag a slider then, tap it first.)
                    _touch = TouchMode.Scroll;
                    Scroll(x - _startX, y - _startY);
                    _sentX = x; _sentY = y;
                }
                else
                {
                    // A panel, a bar, a dialog: the press shows whether something there wants the drag.
                    _touch = TouchMode.Press;
                    Button(true, MouseButton.Left, _startX, _startY);
                    _probed = false; _probeAt = _queued;
                }
                return;
            }
            case TouchMode.Press:
                if (!_probed) return;
                if (_ui!.Active != 0 || _ui.IsEditingText) { _touch = TouchMode.LeftDrag; MoveTo(x, y); }
                else
                {
                    // Nothing took the press: it is let go where it was made (nothing there to click), and the
                    // finger scrolls from now on.
                    Button(false, MouseButton.Left, _startX, _startY);
                    _touch = TouchMode.Scroll;
                    Scroll(x - _startX, y - _startY);
                    _sentX = x; _sentY = y;
                }
                return;
            case TouchMode.LeftDrag:
            case TouchMode.Orbit:
                MoveTo(x, y);
                return;
            case TouchMode.Scroll:
                Scroll(x - _sentX, y - _sentY);
                _sentX = x; _sentY = y;
                return;
            case TouchMode.TwoView:
            case TouchMode.TwoScroll:
            {
                if (Fingers.Count < 2) return;
                var (cx, cy, spread) = Pair();
                if (_touch == TouchMode.TwoScroll) { Scroll(cx - _sentX, cy - _sentY); _sentX = cx; _sentY = cy; return; }
                // The middle button's drag slides the view by what the middle of the fingers moved; the wheel zooms
                // about the pointer, which is at that middle, by exactly what the fingers' distance changed.
                MoveTo(cx, cy);
                if (spread > 1 && _spread > 1 && Math.Abs(spread - _spread) > 0.01)
                {
                    Queue(InputEvent.ScrollEvent(_mods, cx, cy, 0, Math.Log(spread / _spread) / -Math.Log(NotchZoom)));
                    _spread = spread;
                }
                return;
            }
        }
    }

    /// <summary>A second finger came down: two fingers slide and zoom the view, or scroll a panel.</summary>
    private static void SecondFinger()
    {
        switch (_touch)
        {
            case TouchMode.Pending: break;
            // (A view being turned goes over to two fingers; a drag that has hold of something keeps it.)
            case TouchMode.Orbit: Button(false, MouseButton.Right, _sentX, _sentY); break;
            default: return;
        }
        var (cx, cy, spread) = Pair();
        bool view = _probed ? _view3d!.PointerOn != View3DEditor.PointerPlace.Elsewhere
            : _view3d!.Camera.Viewport.Contains((float)(_startX * K), (float)(_startY * K));
        _spread = spread;
        if (view)
        {
            _touch = TouchMode.TwoView;
            // The middle button slides the view in the Fusion style; in the Blender style it is Shift + middle.
            if (_wb?.Prefs.Navigation == NavigationStyle.Blender) _mods |= KeyModifiers.Shift; else _mods &= ~KeyModifiers.Shift;
            MoveTo(cx, cy, jump: true);
            Button(true, MouseButton.Middle, cx, cy);
        }
        else
        {
            _touch = TouchMode.TwoScroll;
            _sentX = cx; _sentY = cy;
        }
    }

    private static void Lifted(int which, bool cancelled)
    {
        var (_, x, y) = Fingers[which];
        switch (_touch)
        {
            case TouchMode.Pending:
            {
                if (cancelled) break;
                double dx = x - _startX, dy = y - _startY;
                if (dx * dx + dy * dy >= TouchSlop * TouchSlop) break;      // a flick too quick to tell what it was on
                double now = Clock.Elapsed.TotalSeconds, tx = _startX, ty = _startY;
                // A second tap lands near the first, not on it: it is given the first one's place, so that the
                // interface (which allows a mouse 6 pixels) takes the two for a double click.
                double ddx = tx - _lastTapX, ddy = ty - _lastTapY;
                if (now - _lastTapTime <= DoubleTapSeconds && ddx * ddx + ddy * ddy <= DoubleTapDistance * DoubleTapDistance) { tx = _lastTapX; ty = _lastTapY; _lastTapTime = -10; }
                else { _lastTapTime = now; _lastTapX = tx; _lastTapY = ty; }
                Button(true, MouseButton.Left, tx, ty);
                Button(false, MouseButton.Left, tx, ty);
                break;
            }
            case TouchMode.Press:
            case TouchMode.LeftDrag:
                if (which == 0) Button(false, MouseButton.Left, cancelled ? _sentX : x, cancelled ? _sentY : y); else return;
                break;
            case TouchMode.Orbit:
                if (which == 0) Button(false, MouseButton.Right, _sentX, _sentY); else return;
                break;
            case TouchMode.Scroll:
                if (which != 0) return;
                break;
            case TouchMode.TwoView:
                if (which > 1) return;
                Button(false, MouseButton.Middle, _sentX, _sentY);
                _mods &= ~KeyModifiers.Shift;
                break;
            case TouchMode.TwoScroll:
                if (which > 1) return;
                break;
            default: return;
        }
        _touch = TouchMode.Done;
    }

    /// <summary>The middle of the first two fingers and the distance between them.</summary>
    private static (double X, double Y, double Spread) Pair()
    {
        var (_, ax, ay) = Fingers[0];
        var (_, bx, by) = Fingers[1];
        return ((ax + bx) / 2, (ay + by) / 2, Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by)));
    }

    /// <summary>Moves the pointer; a jump is a move that is not part of a drag (it carries no distance).</summary>
    private static void MoveTo(double x, double y, bool jump = false)
    {
        Queue(InputEvent.MouseMoveEvent(_mods, x, y, jump ? 0 : x - _sentX, jump ? 0 : y - _sentY));
        _sentX = x; _sentY = y;
    }

    private static void Button(bool down, MouseButton button, double x, double y) => Queue(InputEvent.MouseButtonEvent(down, button, _mods, x, y));

    /// <summary>Scrolls what is under the pointer by a finger's movement (CSS pixels): the content follows the finger.</summary>
    private static void Scroll(double dx, double dy)
    {
        if (dx == 0 && dy == 0) return;
        Queue(InputEvent.ScrollEvent(_mods, _startX, _startY, dx * K / NotchPixels, dy * K / NotchPixels));
    }

    // ---------------------------------------------------------------- the keyboard on the screen

    private static bool _typing;

    /// <summary>
    /// After a frame: tells the page when a text field took or lost the keyboard. On a device without keys the
    /// page then brings up the keyboard on the screen, or puts it away (page.js).
    /// </summary>
    private static void SayTyping()
    {
        bool typing = _ui!.IsEditingText;
        if (typing == _typing) return;
        _typing = typing;
        ShowKeyboard(typing);
    }

    /// <summary>Tells the page that a text field has (or no longer has) the keyboard.</summary>
    [JSImport("showKeyboard", "tarazed-host")]
    private static partial void ShowKeyboard(bool on);
}
