using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ScreenToGif.Capture;

/// <summary>
/// Interop between Vortice (Direct3D 11) and the Windows.Graphics.Capture API, plus checks for what the running Windows version supports.
/// https://learn.microsoft.com/windows/uwp/audio-video-camera/screen-capture
/// </summary>
public static class GraphicsCaptureHelper
{
    private const string SessionTypeName = "Windows.Graphics.Capture.GraphicsCaptureSession";

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);

        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    /// <summary>
    /// The IID of the IGraphicsCaptureItem interface.
    /// </summary>
    private static Guid _graphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    /// <summary>
    /// The IID of the ID3D11Texture2D interface.
    /// </summary>
    private static Guid _texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    /// <summary>
    /// True when Windows.Graphics.Capture can be used: Windows 10 version 2004 or newer, which also allows hiding the mouse cursor.
    /// </summary>
    [SupportedOSPlatformGuard("windows10.0.19041.0")]
    public static bool IsSupported
    {
        get
        {
            try
            {
                return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && GraphicsCaptureSession.IsSupported();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// True when each captured frame reports which areas changed (Windows 11 version 24H2 or newer).
    /// </summary>
    [SupportedOSPlatformGuard("windows10.0.26100.0")]
    internal static bool IsDirtyRegionSupported => DirtyRegionSupport.Value;

    /// <summary>
    /// Cached, because it's checked for each captured frame.
    /// </summary>
    private static readonly Lazy<bool> DirtyRegionSupport = new(() => IsSupported && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && ApiInformation.IsPropertyPresent(SessionTypeName, "DirtyRegionMode"));

    /// <summary>
    /// True when the yellow border around the captured screen can be turned off (Windows 11 or newer).
    /// </summary>
    [SupportedOSPlatformGuard("windows10.0.20348.0")]
    internal static bool IsBorderOptional => IsSupported && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && ApiInformation.IsPropertyPresent(SessionTypeName, "IsBorderRequired");

    /// <summary>
    /// Wraps a Direct3D 11 device so that Windows.Graphics.Capture can use it.
    /// </summary>
    [SupportedOSPlatform("windows10.0.19041.0")]
    internal static IDirect3DDevice CreateDirect3DDevice(ID3D11Device device)
    {
        using var dxgiDevice = device.QueryInterface<IDXGIDevice>();

        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var pointer));

        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    /// <summary>
    /// Creates a capture item for a whole monitor.
    /// </summary>
    [SupportedOSPlatform("windows10.0.19041.0")]
    internal static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitorHandle)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
        var pointer = interop.CreateForMonitor(monitorHandle, ref _graphicsCaptureItemIid);

        try
        {
            return GraphicsCaptureItem.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    /// <summary>
    /// Gets the Direct3D 11 texture behind a captured frame. The caller must dispose it.
    /// </summary>
    [SupportedOSPlatform("windows10.0.19041.0")]
    internal static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();

        return new ID3D11Texture2D(access.GetInterface(ref _texture2DIid));
    }
}
