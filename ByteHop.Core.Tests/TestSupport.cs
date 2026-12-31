using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Core.Devices;
using ByteHop.Core.Settings;

namespace ByteHop.Core.Tests;

/// <summary>A temporary folder that is deleted again after the test.</summary>
internal sealed class TestFolder : IDisposable
{
    public TestFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bytehop-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <param name="relativePath">With <c>/</c> between folders; the file gets the system's separator.</param>
    public string CreateFile(string relativePath, string content = "test")
    {
        var file = Combine(relativePath.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

internal static class TestDevices
{
    /// <summary>The desktop device of the system the tests run on, with its data in a test folder.</summary>
    public static DesktopDevice CreateDesktop(string dataDirectory, TimeProvider? time = null,
        DeviceSettings? settings = null)
    {
        settings ??= new DeviceSettings { DeviceId = "test", GeneratedName = "BlueFoxRiver" };
        if (OperatingSystem.IsWindows())
        {
            return new WindowsDevice(settings, time: time, dataDirectory: dataDirectory);
        }

        return new LinuxDevice(settings, time: time, dataDirectory: dataDirectory);
    }
}

/// <summary>A TCP relay that holds each direction to a rate, like a slow network.</summary>
internal sealed class SlowLink : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();

    private SlowLink(TcpListener listener)
    {
        _listener = listener;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public static SlowLink Start(int targetPort, double bytesPerSecond)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var link = new SlowLink(listener);
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var inbound = await listener.AcceptTcpClientAsync(link._stop.Token);
                    var outbound = new TcpClient { NoDelay = true };
                    await outbound.ConnectAsync(IPAddress.Loopback, targetPort, link._stop.Token);
                    inbound.NoDelay = true;
                    _ = Pump(inbound.GetStream(), outbound.GetStream(), bytesPerSecond, link._stop.Token);
                    _ = Pump(outbound.GetStream(), inbound.GetStream(), bytesPerSecond, link._stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // stopped
            }
        });
        return link;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private static async Task Pump(Stream from, Stream to, double rate,
        CancellationToken stop)
    {
        var buffer = new byte[64 * 1024];
        var clock = Stopwatch.StartNew();
        double sentUntil = 0;
        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer, stop);
                if (read == 0)
                {
                    to.Close();
                    return;
                }

                sentUntil = Math.Max(sentUntil, clock.Elapsed.TotalSeconds) + read / rate;
                var wait = sentUntil - clock.Elapsed.TotalSeconds;
                if (wait > 0.002)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait), stop);
                }

                await to.WriteAsync(buffer.AsMemory(0, read), stop);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            to.Close();
        }
    }
}

/// <summary>The first bytes of images in several formats: enough for <see cref="Files.ImageHeader"/>, not a picture.</summary>
internal static class TestImages
{
    public static byte[] Png(int width, int height)
    {
        var data = new byte[33];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }
            .CopyTo(data, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        return data;
    }

    /// <summary>Start of image, an EXIF segment in front, then the frame header with the size.</summary>
    public static byte[] Jpeg(int width, int height)
    {
        var exif = new byte[] { 0xFF, 0xE1, 0x00, 0x08, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 };
        var frame = new byte[] { 0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3 };
        return [0xFF, 0xD8, .. exif, .. frame, .. new byte[16]];
    }

    public static byte[] Gif(int width, int height) =>
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0, 0, 0];

    public static byte[] Bmp(int width, int height)
    {
        var data = new byte[54];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), -height); // top-down
        return data;
    }

    /// <summary>Extended WebP (VP8X): sizes minus one in three bytes each.</summary>
    public static byte[] WebP(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8X"u8.CopyTo(data.AsSpan(12));
        var w = width - 1;
        var h = height - 1;
        data[24] = (byte)w;
        data[25] = (byte)(w >> 8);
        data[26] = (byte)(w >> 16);
        data[27] = (byte)h;
        data[28] = (byte)(h >> 8);
        data[29] = (byte)(h >> 16);
        return data;
    }

    public static string Write(TestFolder folder, string relativePath, byte[] data)
    {
        var file = folder.Combine(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
        return file;
    }
}
