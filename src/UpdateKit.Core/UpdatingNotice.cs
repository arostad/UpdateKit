using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UpdateKit;

/// <summary>
/// Small topmost Win32 notice. It does not activate, does not take focus, and has no taskbar button.
/// The window is sized from its text at the monitor DPI. Light and dark follow AppsUseLightTheme.
/// </summary>
public sealed class UpdatingNotice : IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsBorder = 0x00800000;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4;
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmPaint = 0x000F;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmTimer = 0x0113;
    private const uint WmMouseActivate = 0x0021;
    private const uint WmNcCreate = 0x0081;
    private const uint WmDpiChanged = 0x02E0;
    private const int GwlpUserData = -21;
    private const int MaNoActivate = 3;
    private const uint DtCalcRect = 0x00000400;
    private const uint DtNoPrefix = 0x00000800;
    private const uint DtSingleLine = 0x00000020;
    private const uint DtWordBreak = 0x00000010;
    private const uint DtCenter = 0x00000001;
    private const uint DtNoClip = 0x00000100;
    private const int MonitorDefaultToNearest = 2;
    private const int MonitorDefaultToPrimary = 1;
    private const int DefaultGuiFont = 17;
    private const int ColorHighlight = 13;
    private const int Transparent = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int TimerId = 1;

    private static readonly WndProcDelegate WndProcStatic = Dispatch;
    private static readonly IntPtr PerMonitorV2 = new(-4);

    [ThreadStatic]
    private static UpdatingNotice? Current;

    private readonly ManualResetEventSlim _ready = new(false);
    private readonly string _className = "UpdateKitNotice" + Guid.NewGuid().ToString("N");
    private GCHandle _self;
    private Thread? _thread;
    private IntPtr _hwnd;
    private IntPtr _font;
    private bool _stockFont;
    private string _text = "";
    private RgbColor? _accent;
    private IntPtr _parent;
    private NativeRect? _monitorBounds;
    private uint _dpi = 96;
    private bool _wrap;
    private int _phase;
    private bool _light = true;
    private Exception? _failure;
    private volatile bool _closeRequested;
    private bool _disposed;

    public IntPtr WindowHandle => _hwnd;

    public void Show(string text, RgbColor? accentColor, IntPtr parentHwnd = default, NativeRect? monitorBounds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_thread is not null)
        {
            throw new InvalidOperationException("The updating notice is already open.");
        }

        _text = text;
        _accent = accentColor;
        _parent = parentHwnd;
        _monitorBounds = monitorBounds;
        _self = GCHandle.Alloc(this);
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "UpdateKit.UpdatingNotice",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(5)))
        {
            _closeRequested = true;
            throw new TimeoutException("The updating notice did not open.");
        }

        if (_failure is not null || _hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("The updating notice failed to open.", _failure);
        }
    }

    /// <summary>
    /// Shows the notice for <paramref name="duration"/>, until <paramref name="untilSignaled"/> is set, or until either happens.
    /// A zero duration with a signal waits until the signal. Used for screenshot capture.
    /// </summary>
    public static void ShowFor(
        string text,
        RgbColor? accentColor,
        TimeSpan duration,
        WaitHandle? untilSignaled = null,
        IntPtr parentHwnd = default,
        NativeRect? monitorBounds = null)
    {
        if (duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }

        if (duration == TimeSpan.Zero && untilSignaled is null)
        {
            throw new ArgumentException("A duration or a signal is required.", nameof(duration));
        }

        using var notice = new UpdatingNotice();
        notice.Show(text, accentColor, parentHwnd, monitorBounds);
        if (untilSignaled is null)
        {
            Thread.Sleep(duration);
        }
        else if (duration == TimeSpan.Zero)
        {
            untilSignaled.WaitOne();
        }
        else
        {
            untilSignaled.WaitOne(duration);
        }

        notice.Close();
    }

    public void Close()
    {
        _closeRequested = true;
        var hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        var thread = _thread;
        if (thread is not null && thread.IsAlive && Thread.CurrentThread != thread)
        {
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
        if (_thread is null || !_thread.IsAlive)
        {
            _ready.Dispose();
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    private void Run()
    {
        Current = this;
        try
        {
            try
            {
                SetThreadDpiAwarenessContext(PerMonitorV2);
            }
            catch (EntryPointNotFoundException)
            {
            }

            Register();
            if (!TryCreate())
            {
                _failure ??= new InvalidOperationException("CreateWindowExW failed (" + Marshal.GetLastWin32Error() + ").");
                return;
            }

            if (_closeRequested)
            {
                DestroyWindow(_hwnd);
            }

            Msg message;
            while (GetMessageW(out message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }
        catch (Exception exception)
        {
            _failure = exception;
        }
        finally
        {
            Current = null;
            try
            {
                DestroyFont();
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or EntryPointNotFoundException)
            {
            }

            try
            {
                Unregister();
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or EntryPointNotFoundException)
            {
            }

            _hwnd = IntPtr.Zero;
            try
            {
                _ready.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Register()
    {
        var info = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            style = 0x0003, // CS_HREDRAW | CS_VREDRAW
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcStatic),
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = _className,
        };
        if (RegisterClassExW(ref info) == 0 && Marshal.GetLastWin32Error() != 1410)
        {
            throw new InvalidOperationException("RegisterClassExW failed (" + Marshal.GetLastWin32Error() + ").");
        }
    }

    private bool TryCreate()
    {
        _light = WindowsPersonalization.AppsUseLightTheme();
        var monitor = ResolveMonitor();
        _dpi = monitor.Dpi == 0 ? 96 : monitor.Dpi;
        _font = CreateUiFont(_dpi);
        var (clientWidth, clientHeight) = Measure(monitor.Width);
        var outer = new Rect(0, 0, clientWidth, clientHeight);
        var style = WsPopup | WsBorder;
        var exStyle = WsExNoActivate | WsExToolWindow | WsExTopmost;
        AdjustWindowRectEx(ref outer, style, false, exStyle);
        var width = outer.Width;
        var height = outer.Height;
        var x = monitor.X + Math.Max(0, (monitor.Width - width) / 2);
        var y = monitor.Y + Math.Max(0, (monitor.Height - height) / 2);
        _hwnd = CreateWindowExW(
            exStyle,
            _className,
            _text,
            style,
            x,
            y,
            width,
            height,
            IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandleW(null),
            IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            return false;
        }

        ApplyCornerAndColor();
        var windowDpi = GetDpiForWindow(_hwnd);
        if (windowDpi > 0 && windowDpi != _dpi)
        {
            ApplyDpi(windowDpi);
        }

        ShowWindow(_hwnd, SwShowNoActivate);
        UpdateWindow(_hwnd);
        SetTimer(_hwnd, TimerId, 33, IntPtr.Zero);
        _ready.Set();
        return true;
    }

    private void ApplyDpi(uint dpi)
    {
        _dpi = dpi;
        DestroyFont();
        _font = CreateUiFont(_dpi);
        var monitor = ResolveMonitor();
        var (clientWidth, clientHeight) = Measure(monitor.Width);
        var outer = new Rect(0, 0, clientWidth, clientHeight);
        AdjustWindowRectEx(ref outer, WsPopup | WsBorder, false, WsExNoActivate | WsExToolWindow | WsExTopmost);
        var width = outer.Width;
        var height = outer.Height;
        var x = monitor.X + Math.Max(0, (monitor.Width - width) / 2);
        var y = monitor.Y + Math.Max(0, (monitor.Height - height) / 2);
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
    }

    private (int Width, int Height) Measure(int monitorWidth)
    {
        var padX = Dip(16);
        var padY = Dip(12);
        var gap = Dip(10);
        var bar = Dip(4);
        var screen = GetDC(IntPtr.Zero);
        var previous = SelectObject(screen, _font);
        var measured = new Rect(0, 0, 0, 0);
        DrawTextW(screen, _text, -1, ref measured, DtCalcRect | DtNoPrefix | DtSingleLine);
        var textWidth = Math.Max(1, measured.Width);
        var textHeight = Math.Max(1, measured.Height);
        var maxText = Math.Max(Dip(80), monitorWidth - (padX * 2) - Dip(32));
        _wrap = textWidth > maxText;
        if (_wrap)
        {
            measured = new Rect(0, 0, maxText, 0);
            DrawTextW(screen, _text, -1, ref measured, DtCalcRect | DtNoPrefix | DtWordBreak);
            textWidth = Math.Max(1, measured.Width);
            textHeight = Math.Max(1, measured.Height);
        }

        SelectObject(screen, previous);
        ReleaseDC(IntPtr.Zero, screen);
        return (textWidth + (padX * 2), padY + textHeight + gap + bar + padY);
    }

    private int Dip(int dip) => Math.Max(1, ((dip * (int)_dpi) + 48) / 96);

    private IntPtr CreateUiFont(uint dpi)
    {
        var height = -MulDiv(9, (int)dpi, 72);
        var font = CreateFontW(height, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _stockFont = font == IntPtr.Zero;
        return _stockFont ? GetStockObject(DefaultGuiFont) : font;
    }

    private void DestroyFont()
    {
        if (_font != IntPtr.Zero && !_stockFont)
        {
            DeleteObject(_font);
        }

        _font = IntPtr.Zero;
        _stockFont = false;
    }

    private void ApplyCornerAndColor()
    {
        var dark = _light ? 0 : 1;
        DwmSetWindowAttribute(_hwnd, 20, ref dark, sizeof(int));
        var round = 2;
        DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
    }

    private MonitorArea ResolveMonitor()
    {
        if (_parent != IntPtr.Zero && IsWindow(_parent))
        {
            var monitor = MonitorFromWindow(_parent, MonitorDefaultToNearest);
            if (TryMonitor(monitor, out var area))
            {
                return area;
            }
        }

        if (_monitorBounds is { IsEmpty: false } bounds)
        {
            var rect = new Rect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
            if (TryMonitor(monitor, out var area))
            {
                return area;
            }

            return new MonitorArea(bounds.Left, bounds.Top, bounds.Width, bounds.Height, 96);
        }

        var primary = MonitorFromWindow(GetDesktopWindow(), MonitorDefaultToPrimary);
        if (TryMonitor(primary, out var primaryArea))
        {
            return primaryArea;
        }

        return new MonitorArea(0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 96);
    }

    private static bool TryMonitor(IntPtr monitor, out MonitorArea area)
    {
        area = default;
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        uint dpi = 96;
        if (GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
        {
            dpi = dpiX;
        }

        var work = info.rcWork;
        area = new MonitorArea(work.Left, work.Top, Math.Max(1, work.Width), Math.Max(1, work.Height), dpi);
        return true;
    }

    private static IntPtr Dispatch(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        var self = Find(hwnd) ?? Current;
        if (self is null)
        {
            return DefWindowProcW(hwnd, message, wParam, lParam);
        }

        return self.OnMessage(hwnd, message, wParam, lParam);
    }

    private static UpdatingNotice? Find(IntPtr hwnd)
    {
        var raw = GetUser(hwnd);
        if (raw == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var handle = GCHandle.FromIntPtr(raw);
            return handle.Target as UpdatingNotice;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmNcCreate:
                SetUser(hwnd, GCHandle.ToIntPtr(_self));
                return DefWindowProcW(hwnd, message, wParam, lParam);
            case WmEraseBkgnd:
                return (IntPtr)1;
            case WmMouseActivate:
                return (IntPtr)MaNoActivate;
            case WmTimer:
                _phase = (_phase + 4) % 100;
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;
            case WmDpiChanged:
                ApplyDpi((uint)(wParam.ToInt64() & 0xFFFF));
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;
            case WmPaint:
                Paint(hwnd);
                return IntPtr.Zero;
            case WmClose:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WmDestroy:
                KillTimer(hwnd, TimerId);
                SetUser(hwnd, IntPtr.Zero);
                PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, message, wParam, lParam);
        }
    }

    private void Paint(IntPtr hwnd)
    {
        var paint = new PaintStruct();
        var screen = BeginPaint(hwnd, ref paint);
        GetClientRect(hwnd, out var client);
        var width = Math.Max(1, client.Width);
        var height = Math.Max(1, client.Height);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previousBitmap = SelectObject(memory, bitmap);
        var background = _light ? Rgb(249, 249, 249) : Rgb(32, 32, 32);
        var brush = CreateSolidBrush(background);
        FillRect(memory, ref client, brush);
        DeleteObject(brush);

        var previousFont = SelectObject(memory, _font);
        SetBkMode(memory, Transparent);
        SetTextColor(memory, _light ? Rgb(28, 28, 28) : Rgb(255, 255, 255));
        var padX = Dip(16);
        var padY = Dip(12);
        var textRect = new Rect(padX, padY, width - padX, height - padY);
        var format = DtNoPrefix | DtCenter | DtNoClip | (_wrap ? DtWordBreak : DtSingleLine);
        DrawTextW(memory, _text, -1, ref textRect, format);
        SelectObject(memory, previousFont);

        var accent = _accent ?? WindowsPersonalization.SystemAccent();
        var barHeight = Dip(4);
        var barTop = height - padY - barHeight;
        var bar = new Rect(padX, barTop, width - padX, barTop + barHeight);
        var track = CreateSolidBrush(_light ? Rgb(220, 220, 220) : Rgb(64, 64, 64));
        FillRect(memory, ref bar, track);
        DeleteObject(track);
        var span = Math.Max(1, bar.Width);
        var chunk = Math.Max(barHeight * 3, span / 3);
        var travel = span + chunk;
        var offset = (int)((_phase / 100.0) * travel) - chunk;
        var chunkRect = new Rect(
            Math.Max(bar.Left, bar.Left + offset),
            bar.Top,
            Math.Min(bar.Right, bar.Left + offset + chunk),
            bar.Bottom);
        if (chunkRect.Width > 0)
        {
            var chunkBrush = CreateSolidBrush(Rgb(accent.R, accent.G, accent.B));
            FillRect(memory, ref chunkRect, chunkBrush);
            DeleteObject(chunkBrush);
        }

        BitBlt(screen, 0, 0, width, height, memory, 0, 0, SrcCopy);
        SelectObject(memory, previousBitmap);
        DeleteObject(bitmap);
        DeleteDC(memory);
        EndPaint(hwnd, ref paint);
    }

    private void Unregister()
    {
        if (_className.Length > 0)
        {
            UnregisterClassW(_className, GetModuleHandleW(null));
        }
    }

    private static int Rgb(byte red, byte green, byte blue) => red | (green << 8) | (blue << 16);

    private static int MulDiv(int number, int numerator, int denominator) =>
        (int)Math.Round(number * (double)numerator / denominator, MidpointRounding.AwayFromZero);

    private readonly record struct MonitorArea(int X, int Y, int Width, int Height, uint Dpi);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public Rect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Width => Right - Left;

        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr hdc;
        public int fErase;
        public int left;
        public int top;
        public int right;
        public int bottom;
        public int fRestore;
        public int fIncUpdate;
        public int r0;
        public int r1;
        public int r2;
        public int r3;
        public int r4;
        public int r5;
        public int r6;
        public int r7;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    private static void SetUser(IntPtr hwnd, IntPtr value)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtrW(hwnd, GwlpUserData, value);
        }
        else
        {
            SetWindowLongW(hwnd, GwlpUserData, value.ToInt32());
        }
    }

    private static IntPtr GetUser(IntPtr hwnd)
    {
        if (IntPtr.Size == 8)
        {
            return GetWindowLongPtrW(hwnd, GwlpUserData);
        }

        return new IntPtr(GetWindowLongW(hwnd, GwlpUserData));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int exStyle,
        string className,
        string windowName,
        int style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool UpdateWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetMessageW(out Msg message, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool TranslateMessage(ref Msg message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DispatchMessageW(ref Msg message);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr BeginPaint(IntPtr hwnd, ref PaintStruct paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetTimer(IntPtr hwnd, nint id, uint milliseconds, IntPtr procedure);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool KillTimer(IntPtr hwnd, nint id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DrawTextW(IntPtr hdc, string text, int count, ref Rect rect, uint format);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int FillRect(IntPtr hdc, ref Rect rect, IntPtr brush);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool AdjustWindowRectEx(ref Rect rect, int style, bool menu, int exStyle);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursor);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string? module);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern uint SetTextColor(IntPtr hdc, int color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CreateFontW(
        int height,
        int width,
        int escapement,
        int orientation,
        int weight,
        uint italic,
        uint underline,
        uint strikeOut,
        uint charSet,
        uint outPrecision,
        uint clipPrecision,
        uint quality,
        uint pitchAndFamily,
        string face);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr GetStockObject(int obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateSolidBrush(int color);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint rop);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

internal static class WindowsPersonalization
{
    public static bool AppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int theme)
            {
                return theme != 0;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return true;
    }

    public static RgbColor SystemAccent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int color)
            {
                return new RgbColor((byte)color, (byte)(color >> 8), (byte)(color >> 16));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        var system = GetSysColor(13);
        return new RgbColor((byte)system, (byte)(system >> 8), (byte)(system >> 16));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSysColor(int index);
}
