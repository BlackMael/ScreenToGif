using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using ScreenToGif.Model;
using ScreenToGif.Native.Helpers;
using ScreenToGif.Util;
using ScreenToGif.Util.Settings;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Application = System.Windows.Application;
using Box = Vortice.Mathematics.Box;
using MapFlags = Vortice.Direct3D11.MapFlags;
using Monitor = ScreenToGif.Domain.Models.Native.Monitor;
using Rect = System.Windows.Rect;

namespace ScreenToGif.Capture;

/// <summary>
/// Frame capture using the Windows.Graphics.Capture API, saving frames as files or to the memory cache.
///
/// Windows delivers a new frame whenever the screen changes. Each one is copied into a backing texture as it arrives,
/// and each capture tick reads the latest content from there, so the recording keeps its own timing.
///
/// When only changes should be captured, Windows 11 24H2 or newer reports which areas changed in each frame.
/// Older versions compare the pixels of the capture region with the previous frame instead.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal class GraphicsCapture : BaseCapture
{
    #region Variables

    private const DirectXPixelFormat CaptureFormat =DirectXPixelFormat.B8G8R8A8UIntNormalized;

    private static readonly FeatureLevel[] DefaultFeatureLevels =
    [
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0
    ];

    private readonly bool _onlyChanges;
    private readonly bool _useCache;

    /// <summary>
    /// Guards the backing texture and the flags below, which are written by the frame arrival thread and read by the capture tick.
    /// </summary>
    private readonly Lock _lock = new();

    private ID3D11Device _device;
    private IDirect3DDevice _captureDevice;
    private GraphicsCaptureItem _item;
    private Direct3D11CaptureFramePool _framePool;
    private GraphicsCaptureSession _session;
    private SizeInt32 _poolSize;

    /// <summary>
    /// Holds the latest content of the capture region, on the GPU.
    /// </summary>
    private ID3D11Texture2D _backingTexture;

    /// <summary>
    /// Copy of the backing texture that the CPU can read.
    /// </summary>
    private ID3D11Texture2D _stagingTexture;

    /// <summary>
    /// The capture region, relative to the top left corner of the captured monitor.
    /// </summary>
    private int _regionLeft;
    private int _regionTop;

    /// <summary>
    /// Volatile, because a manual capture waits for it outside the lock.
    /// </summary>
    private volatile bool _hasContent;
    private bool _hasChanged;
    private bool _useDirtyRegions;
    private bool _isCursorEnabled;

    /// <summary>
    /// The pixels of the last captured frame, used to detect changes when the dirty regions are not available.
    /// </summary>
    private byte[] _previousPixels;

    private FileStream _fileStream;
    private BufferedStream _bufferedStream;
    private DeflateStream _compressStream;

    #endregion

    public GraphicsCapture(bool onlyChanges, bool useCache)
    {
        _onlyChanges = onlyChanges;
        _useCache = useCache;
    }

    public override void Start(int delay, int left, int top, int width, int height, double dpi, ProjectInfo project)
    {
        base.Start(delay, left, top, width, height, dpi, project);

        //Only set as Started after actually finishing starting.
        WasStarted = false;

        Initialize();

        if (_useCache)
        {
            _fileStream = new FileStream(project.CachePath, FileMode.Create, FileAccess.Write, FileShare.None);
            _bufferedStream = new BufferedStream(_fileStream, UserSettings.All.MemoryCacheSize * 1048576); //Each 1 MB has 1_048_576 bytes.
            _compressStream = new DeflateStream(_bufferedStream, UserSettings.All.CaptureCompression, true);
        }

        WasStarted = true;
    }

    public override void ResetConfiguration()
    {
        DisposeInternal();
        Initialize();
    }

    private void Initialize()
    {
        var monitor = GetMonitor();

        _regionLeft = Left - (int)monitor.NativeBounds.Left;
        _regionTop = Top - (int)monitor.NativeBounds.Top;

        _device = D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport, DefaultFeatureLevels);

        using (var multiThread = _device.QueryInterface<ID3D11Multithread>())
            multiThread.SetMultithreadProtected(true);

        _backingTexture = CreateTexture(BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None);
        _stagingTexture = CreateTexture(BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);

        _captureDevice = GraphicsCaptureHelper.CreateDirect3DDevice(_device);
        _item = GraphicsCaptureHelper.CreateItemForMonitor(monitor.Handle);
        _poolSize = _item.Size;

        lock (_lock)
        {
            _hasContent = false;
            _hasChanged = false;
            _previousPixels = null;
        }

        //A free threaded pool raises FrameArrived on a worker thread, so the UI thread is never needed.
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(_captureDevice, CaptureFormat, 2, _poolSize);
        _framePool.FrameArrived += FramePool_FrameArrived;

        _session = _framePool.CreateCaptureSession(_item);
        _isCursorEnabled = UserSettings.All.ShowCursor;
        _session.IsCursorCaptureEnabled = _isCursorEnabled;

        _useDirtyRegions = _onlyChanges && GraphicsCaptureHelper.IsDirtyRegionSupported;

        if (_useDirtyRegions && GraphicsCaptureHelper.IsDirtyRegionSupported)
            EnableDirtyRegions(_session);

        if (GraphicsCaptureHelper.IsBorderOptional)
            TryRemoveBorder(_session);

        _session.StartCapture();
    }

    private Monitor GetMonitor()
    {
        var monitors = MonitorHelper.AllMonitors;

        var monitor = monitors.FirstOrDefault(f => f.Name == DeviceName) ?? MonitorHelper.MostIntersected(monitors, new Rect(Left, Top, Width, Height));

        return monitor ?? throw new Exception($"Could not find a proper screen for the area of L: {Left}, T: {Top}, Width: {Width}, Height: {Height}.");
    }

    private ID3D11Texture2D CreateTexture(BindFlags bindFlags, ResourceUsage usage, CpuAccessFlags cpuAccessFlags)
    {
        var description = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, bindFlags, usage, cpuAccessFlags, 1, 0, ResourceOptionFlags.None);

        return _device.CreateTexture2D(description);
    }

    [SupportedOSPlatform("windows10.0.26100.0")]
    private static void EnableDirtyRegions(GraphicsCaptureSession session)
    {
        //Only reports the changed areas, the frames still have the full content.
        session.DirtyRegionMode = GraphicsCaptureDirtyRegionMode.ReportOnly;
    }

    [SupportedOSPlatform("windows10.0.20348.0")]
    private static void TryRemoveBorder(GraphicsCaptureSession session)
    {
        try
        {
            //Desktop apps get access right away, but the request is still needed before the border can be removed.
            var request = Task.Run(async () => await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless));

            if (request.Wait(TimeSpan.FromSeconds(2)) && request.Result == global::Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed)
                session.IsBorderRequired = false;
        }
        catch (Exception e)
        {
            LogWriter.Log(e, "It was not possible to remove the capture border.");
        }
    }

    private void FramePool_FrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            lock (_lock)
            {
                //The capture was stopped.
                if (_framePool == null)
                    return;

                using var frame = sender.TryGetNextFrame();

                if (frame == null)
                    return;

                var changed = !_hasContent || !_useDirtyRegions || !GraphicsCaptureHelper.IsDirtyRegionSupported || HasChangesInRegion(frame);

                using (var texture = GraphicsCaptureHelper.GetTexture(frame.Surface))
                    CopyRegion(texture);

                _hasContent = true;
                _hasChanged |= changed;

                //The monitor resolution changed, so the pool must be recreated with the new size.
                if (frame.ContentSize.Width != _poolSize.Width || frame.ContentSize.Height != _poolSize.Height)
                {
                    _poolSize = frame.ContentSize;
                    sender.Recreate(_captureDevice, CaptureFormat, 2, _poolSize);
                }
            }
        }
        catch (Exception e)
        {
            LogWriter.Log(e, "It was not possible to process a frame from Windows.Graphics.Capture.");
        }
    }

    /// <summary>
    /// Copies the part of the captured monitor that is within the capture region to the backing texture.
    /// </summary>
    private void CopyRegion(ID3D11Texture2D texture)
    {
        var description = texture.Description;

        //Crop the capture region to the size of the monitor.
        var left = Math.Max(_regionLeft, 0);
        var top = Math.Max(_regionTop, 0);
        var right = Math.Min(_regionLeft + Width, (int)description.Width);
        var bottom = Math.Min(_regionTop + Height, (int)description.Height);

        if (right <= left || bottom <= top)
            return;

        _device.ImmediateContext.CopySubresourceRegion(_backingTexture, 0, (uint)(left - _regionLeft), (uint)(top - _regionTop), 0, texture, 0, new Box(left, top, 0, right, bottom, 1));
    }

    [SupportedOSPlatform("windows10.0.26100.0")]
    private bool HasChangesInRegion(Direct3D11CaptureFrame frame)
    {
        IReadOnlyList<RectInt32> regions = frame.DirtyRegions;

        if (regions == null)
            return true;

        foreach (var region in regions)
        {
            if (region.X < _regionLeft + Width && region.X + region.Width > _regionLeft && region.Y < _regionTop + Height && region.Y + region.Height > _regionTop)
                return true;
        }

        return false;
    }

    public override int Capture(FrameInfo frame)
    {
        return CaptureFrame(frame, false, false);
    }

    public override async Task<int> CaptureAsync(FrameInfo frame)
    {
        return await Task.Factory.StartNew(() => Capture(frame));
    }

    public override int CaptureWithCursor(FrameInfo frame)
    {
        return CaptureFrame(frame, true, false);
    }

    public override async Task<int> CaptureWithCursorAsync(FrameInfo frame)
    {
        return await Task.Factory.StartNew(() => CaptureWithCursor(frame));
    }

    public override int ManualCapture(FrameInfo frame, bool showCursor = false)
    {
        return CaptureFrame(frame, showCursor, true);
    }

    public override async Task<int> ManualCaptureAsync(FrameInfo frame, bool showCursor = false)
    {
        return await Task.Factory.StartNew(() => ManualCapture(frame, showCursor));
    }

    /// <summary>
    /// Captures the latest content of the capture region.
    /// </summary>
    /// <param name="frame">The frame to fill.</param>
    /// <param name="showCursor">True if the mouse cursor should be part of the frame.</param>
    /// <param name="isManual">True if the frame was asked for by the user, so it's captured even without changes.</param>
    /// <returns>The number of captured frames.</returns>
    private int CaptureFrame(FrameInfo frame, bool showCursor, bool isManual)
    {
        try
        {
            if (_isCursorEnabled != showCursor)
            {
                _session.IsCursorCaptureEnabled = showCursor;
                _isCursorEnabled = showCursor;
            }

            //Right after starting, the first frame may not have arrived yet.
            if (isManual)
                SpinWait.SpinUntil(() => _hasContent, TimeSpan.FromSeconds(1));

            lock (_lock)
            {
                if (!_hasContent)
                    return FrameCount;

                if (_onlyChanges && !isManual && !_hasChanged)
                    return FrameCount;

                _hasChanged = false;
                _device.ImmediateContext.CopyResource(_stagingTexture, _backingTexture);
            }

            var pixels = ReadPixels();

            if (pixels == null)
                return FrameCount;

            if (_onlyChanges && !_useDirtyRegions)
            {
                //Nothing was changed within the capture region, so ignore this frame.
                if (!isManual && _previousPixels != null && pixels.AsSpan().SequenceEqual(_previousPixels))
                    return FrameCount;

                _previousPixels = pixels;
            }

            //Set frame details.
            FrameCount++;
            frame.Path = $"{Project.FullPath}{FrameCount}.png";
            frame.Delay = FrameRate.GetMilliseconds();

            if (_useCache)
            {
                frame.DataLength = pixels.LongLength;
                frame.Data = pixels;
            }
            else
            {
                frame.Image = CreateBitmap(pixels);
            }

            if (IsAcceptingFrames)
                BlockingCollection.Add(frame);

            return FrameCount;
        }
        catch (Exception ex)
        {
            LogWriter.Log(ex, "It was not possible to finish capturing the frame with Windows.Graphics.Capture.");

            if (IsAcceptingFrames)
                Application.Current.Dispatcher.Invoke(() => OnError?.Invoke(ex));

            return FrameCount;
        }
    }

    /// <summary>
    /// Reads the pixels of the staging texture as BGRA, without the row padding.
    /// </summary>
    private byte[] ReadPixels()
    {
        var data = _device.ImmediateContext.Map(_stagingTexture, 0, MapMode.Read, MapFlags.None);

        try
        {
            if (data.DataPointer == IntPtr.Zero)
                return null;

            var rowLength = Width * 4;
            var pixels = new byte[rowLength * Height];

            for (var y = 0; y < Height; y++)
                Marshal.Copy(IntPtr.Add(data.DataPointer, y * (int)data.RowPitch), pixels, y * rowLength, rowLength);

            return pixels;
        }
        finally
        {
            _device.ImmediateContext.Unmap(_stagingTexture, 0);
        }
    }

    private System.Drawing.Bitmap CreateBitmap(byte[] pixels)
    {
        var bitmap = new System.Drawing.Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);

        try
        {
            //32 bits per pixel, so the stride is always the width times 4.
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    public override void Save(FrameInfo frame)
    {
        if (_useCache)
        {
            _compressStream.WriteBytes(frame.Data);
            _compressStream.Flush();

            frame.Data = null;
        }
        else
        {
            frame.Image?.Save(frame.Path);
            frame.Image?.Dispose();
            frame.Image = null;
        }

        Project.Frames.Add(frame);
    }

    public override async Task Stop()
    {
        if (!WasStarted)
            return;

        //Stop the consumer thread first so it can finish saving the frames.
        await base.Stop();

        DisposeInternal();

        if (!_useCache)
            return;

        await _compressStream.DisposeAsync();

        await _bufferedStream.FlushAsync();
        await _fileStream.FlushAsync();

        await _bufferedStream.DisposeAsync();
        await _fileStream.DisposeAsync();
    }

    private void DisposeInternal()
    {
        GraphicsCaptureSession session;
        Direct3D11CaptureFramePool framePool;
        IDirect3DDevice captureDevice;
        ID3D11Texture2D backingTexture;
        ID3D11Texture2D stagingTexture;
        ID3D11Device device;

        //Detach everything while holding the lock, so a frame that is still arriving finishes first and the next ones are ignored.
        lock (_lock)
        {
            if (_framePool != null)
                _framePool.FrameArrived -= FramePool_FrameArrived;

            session = _session;
            framePool = _framePool;
            captureDevice = _captureDevice;
            backingTexture = _backingTexture;
            stagingTexture = _stagingTexture;
            device = _device;

            _session = null;
            _framePool = null;
            _item = null;
            _captureDevice = null;
            _backingTexture = null;
            _stagingTexture = null;
            _device = null;
        }

        //Disposed outside the lock, because closing the pool may wait for a frame arrival that is waiting for the lock.
        session?.Dispose();
        framePool?.Dispose();
        captureDevice?.Dispose();
        backingTexture?.Dispose();
        stagingTexture?.Dispose();
        device?.Dispose();
    }
}
