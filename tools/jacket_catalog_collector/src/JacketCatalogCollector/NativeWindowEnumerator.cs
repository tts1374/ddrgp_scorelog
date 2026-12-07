using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace JacketCatalogCollector;

public sealed class NativeWindowEnumerator(bool captureCandidatePreviews = true) : IWindowEnumerator
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;
    private const uint PrintWindowClientOnly = 0x00000001;
    private const string TargetProcessName = "ddr-konaste";
    private const int TargetClientWidth = 1280;
    private const int TargetClientHeight = 720;

    public Task<IReadOnlyList<WindowCandidate>> EnumerateAsync(
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<WindowCandidate>>(() =>
    {
        var candidates = new List<WindowCandidate>();
        EnumWindows((handle, _) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = TryGetSnapshot(handle);
            if (snapshot is null)
            {
                return true;
            }
            var reasons = CandidateReasons(snapshot);
            if (reasons.Count == 0)
            {
                return true;
            }
            candidates.Add(new WindowCandidate(
                snapshot,
                string.Join(", ", reasons),
                captureCandidatePreviews ? TryCapturePreview(snapshot) : null));
            return true;
        }, 0);
        return candidates.OrderBy(candidate => candidate.Identity.ProcessId).ThenBy(
            candidate => candidate.Identity.Handle).ToList();
    }, cancellationToken);

    public WindowIdentitySnapshot? TryGetSnapshot(nint handle)
    {
        if (handle == 0 || !IsWindow(handle))
        {
            return null;
        }
        GetWindowThreadProcessId(handle, out var processIdValue);
        if (processIdValue == 0 || processIdValue > int.MaxValue)
        {
            return null;
        }
        var title = GetWindowTextValue(handle);
        var className = GetClassNameValue(handle);
        if (!GetClientRect(handle, out var rect))
        {
            return null;
        }
        if (TryGetProcessIdentity(processIdValue) is not { } process)
        {
            return null;
        }

        return new WindowIdentitySnapshot(
            handle,
            (int)processIdValue,
            process.StartTicks,
            process.Name,
            title,
            className,
            Math.Max(0, rect.Right - rect.Left),
            Math.Max(0, rect.Bottom - rect.Top),
            IsWindowVisible(handle),
            IsIconic(handle));
    }

    internal static (string Name, long StartTicks)? TryGetProcessIdentity(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }
        try
        {
            if (!GetProcessTimes(process, out var creationTime, out _, out _, out _)
                || ReadProcessImageName(process) is not { Length: > 0 } name)
            {
                return null;
            }
            var fileTime = ((long)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime;
            return (name, DateTime.FromFileTimeUtc(fileTime).Ticks);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static string? ReadProcessImageName(nint process)
    {
        var path = new StringBuilder(260);
        var length = (uint)path.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, path, ref length))
        {
            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                return null;
            }
            length = (uint)path.EnsureCapacity(32768);
            if (!QueryFullProcessImageNameW(process, 0, path, ref length))
            {
                return null;
            }
        }
        return Path.GetFileNameWithoutExtension(path.ToString());
    }

    internal static List<string> CandidateReasons(WindowIdentitySnapshot snapshot)
    {
        return IsDdrGpTarget(snapshot)
            ? ["process name is ddr-konaste and client size is 1280x720"]
            : [];
    }

    internal static bool IsDdrGpTarget(WindowIdentitySnapshot snapshot) =>
        snapshot.ProcessName.Equals(TargetProcessName, StringComparison.OrdinalIgnoreCase)
        && snapshot.ClientWidth == TargetClientWidth
        && snapshot.ClientHeight == TargetClientHeight;

    internal static Int32Rect? GetClientFrameBounds(nint handle, int frameWidth, int frameHeight)
    {
        const int extendedFrameBounds = 9;
        var origin = new NativePoint();
        if (!GetClientRect(handle, out var client) || !ClientToScreen(handle, ref origin)
            || DwmGetWindowAttribute(handle, extendedFrameBounds, out var frame, Marshal.SizeOf<Rect>()) != 0
            || frame.Right - frame.Left != frameWidth || frame.Bottom - frame.Top != frameHeight
            || client.Right - client.Left != TargetClientWidth || client.Bottom - client.Top != TargetClientHeight)
        {
            return null;
        }
        var x = origin.X - frame.Left;
        var y = origin.Y - frame.Top;
        return x < 0 || y < 0 || x > frameWidth - TargetClientWidth || y > frameHeight - TargetClientHeight
            ? null : new Int32Rect(x, y, TargetClientWidth, TargetClientHeight);
    }

    private static byte[]? TryCapturePreview(WindowIdentitySnapshot snapshot)
    {
        if (!ShouldAttemptPreview(snapshot))
        {
            return null;
        }
        nint windowDc = 0;
        nint memoryDc = 0;
        nint bitmap = 0;
        nint previous = 0;
        try
        {
            windowDc = GetDC(snapshot.Handle);
            if (windowDc == 0)
            {
                return null;
            }
            memoryDc = CreateCompatibleDC(windowDc);
            bitmap = CreateCompatibleBitmap(windowDc, snapshot.ClientWidth, snapshot.ClientHeight);
            if (memoryDc == 0 || bitmap == 0)
            {
                return null;
            }
            previous = SelectObject(memoryDc, bitmap);
            if (!PrintWindow(snapshot.Handle, memoryDc, PrintWindowClientOnly))
            {
                return null;
            }
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(
                    Math.Min(snapshot.ClientWidth, 640),
                    Math.Max(1, Math.Min(snapshot.ClientHeight, 360))));
            source.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (previous != 0 && memoryDc != 0)
            {
                SelectObject(memoryDc, previous);
            }
            if (bitmap != 0)
            {
                DeleteObject(bitmap);
            }
            if (memoryDc != 0)
            {
                DeleteDC(memoryDc);
            }
            if (windowDc != 0)
            {
                ReleaseDC(snapshot.Handle, windowDc);
            }
        }
    }

    internal static bool ShouldAttemptPreview(WindowIdentitySnapshot snapshot) =>
        !snapshot.ProcessName.Equals("ddr-konaste", StringComparison.OrdinalIgnoreCase)
        && snapshot.IsVisible
        && !snapshot.IsMinimized
        && snapshot.ClientWidth > 0
        && snapshot.ClientHeight > 0;

    private static string GetWindowTextValue(nint handle)
    {
        var length = GetWindowTextLength(handle);
        var buffer = new StringBuilder(Math.Max(1, length + 1));
        GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string GetClassNameValue(nint handle)
    {
        var buffer = new StringBuilder(256);
        GetClassName(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        nint process, out FILETIME creationTime, out FILETIME exitTime,
        out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder path, ref uint length);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint handle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, StringBuilder text, int maximumCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(nint handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder className, int maximumCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint handle, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint handle, ref NativePoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint handle, int attribute, out Rect rect, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint handle);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint handle, nint deviceContext);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint handle, nint deviceContext, uint flags);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint deviceContext, nint value);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint value);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint deviceContext);
}
