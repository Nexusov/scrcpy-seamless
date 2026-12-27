using System.Runtime.InteropServices;
using ScrcpySeamless.Infrastructure.NativeHost;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests.NativeHost;

public sealed class LinuxMirrorThumbnailTests
{
    [Fact]
    public async Task GridReadsOnlyTheOwnedBackingPixmapAndDropsStaleSamples()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("SCRCPY_TEST_X11_PREVIEW") == "1",
            "Run in an isolated Xvfb display without a window manager.");

        using var display = new TestDisplay();
        int pid = Environment.ProcessId;
        nuint mirror = display.Open(200, 100, 0xFF0000);
        bool alive = true;
        using var preview = new LinuxMirrorThumbnail(pid, () => alive);
        Assert.Null(await preview.CaptureAsync(100, 100));

        display.Mark(mirror, pid);
        var first = await preview.CaptureAsync(100, 100);
        Assert.NotNull(first);
        Assert.Equal((100, 50), (first.Width, first.Height));
        Assert.Equal(0xFF0000, Color(first));

        // This unrelated window completely obscures the mirror.
        display.Open(200, 100, 0x0000FF);
        display.Paint(mirror, 0x00FF00);
        var covered = await preview.CaptureAsync(100, 100);
        Assert.NotNull(covered);
        Assert.Equal(0x00FF00, Color(covered));

        display.Resize(mirror, 100, 200);
        var resized = await preview.CaptureAsync(100, 100);
        Assert.NotNull(resized);
        Assert.Equal((50, 100), (resized.Width, resized.Height));

        var bounded = await preview.CaptureAsync(8192, 8192);
        Assert.NotNull(bounded);
        Assert.Equal((240, 480), (bounded.Width, bounded.Height));
        Assert.Equal(240 * 480 * 4, bounded.Bgra.Length);

        alive = false;
        Assert.Null(await preview.CaptureAsync(100, 100));

        // A writable X11 property alone cannot establish client ownership.
        display.Mark(mirror, pid + 1);
        using var spoofed = new LinuxMirrorThumbnail(pid + 1, () => true);
        Assert.Null(await spoofed.CaptureAsync(100, 100));

        display.Mark(mirror, pid);
        using var next = new LinuxMirrorThumbnail(pid, () => true);
        Assert.NotNull(await next.CaptureAsync(100, 100));
        display.Close(mirror);
        Assert.Null(await next.CaptureAsync(100, 100));
    }

    private static int Color(LinuxMirrorThumbnail.Frame frame) =>
        BitConverter.ToInt32(frame.Bgra, (frame.Height / 2 * frame.Width + frame.Width / 2) * 4) & 0xFFFFFF;

    private sealed class TestDisplay : IDisposable
    {
        private const string Xlib = "libX11.so.6";
        private readonly nint display = XOpenDisplay(0);

        internal nuint Open(uint width, uint height, uint color)
        {
            Assert.NotEqual(0, display);
            nuint window = XCreateSimpleWindow(display, XDefaultRootWindow(display), 0, 0, width, height, 0, 0, color);
            XMapWindow(display, window);
            XSync(display, 0);
            return window;
        }

        internal void Mark(nuint window, int pid)
        {
            nuint atom = XInternAtom(display, "_SCRCPY_SEAMLESS_MIRROR", 0);
            nuint value = (nuint)pid;
            XChangeProperty(display, window, atom, 6, 32, 0, in value, 1);
            XSync(display, 0);
        }

        internal void Paint(nuint window, uint color)
        {
            XSetWindowBackground(display, window, color);
            XClearWindow(display, window);
            XSync(display, 0);
        }

        internal void Resize(nuint window, uint width, uint height)
        {
            XResizeWindow(display, window, width, height);
            XSync(display, 0);
        }

        internal void Close(nuint window)
        {
            XDestroyWindow(display, window);
            XSync(display, 0);
        }

        public void Dispose()
        {
            if (display != 0)
            {
                XCloseDisplay(display);
            }
        }

        [DllImport(Xlib)] private static extern nint XOpenDisplay(nint name);
        [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);
        [DllImport(Xlib)] private static extern nuint XDefaultRootWindow(nint display);
        [DllImport(Xlib)] private static extern nuint XCreateSimpleWindow(nint display, nuint parent,
            int x, int y, uint width, uint height, uint border, nuint foreground, nuint background);
        [DllImport(Xlib)] private static extern int XMapWindow(nint display, nuint window);
        [DllImport(Xlib)] private static extern int XSetWindowBackground(nint display, nuint window, nuint color);
        [DllImport(Xlib)] private static extern int XClearWindow(nint display, nuint window);
        [DllImport(Xlib)] private static extern int XResizeWindow(nint display, nuint window, uint width, uint height);
        [DllImport(Xlib)] private static extern int XDestroyWindow(nint display, nuint window);
        [DllImport(Xlib)] private static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
        [DllImport(Xlib)] private static extern int XChangeProperty(nint display, nuint window, nuint atom,
            nuint type, int format, int mode, in nuint data, int length);
        [DllImport(Xlib)] private static extern int XSync(nint display, int discard);
    }
}
