// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using PCLLF.Desktop.Backend;
using PCLLF.Host.MacOS;
using Xunit;
using Xunit.Abstractions;

namespace PCLLF.Modern.Tests;

public sealed class MacAudioTests(ITestOutputHelper output)
{
    private sealed class NativeFactAttribute : FactAttribute
    {
        public NativeFactAttribute()
        {
            if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("PCLLF_TEST_MAC_AUDIO") != "1")
                Skip = "Opt in on an isolated macOS desktop with PCLLF_TEST_MAC_AUDIO=1.";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Address { internal uint Selector, Scope, Element; }

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(uint obj, in Address property,
        uint qualifierSize, nint qualifier, ref uint size, out uint device);

    [NativeFact]
    public async Task DecodeSilentAlacSeekAndDrainNativeQueueWhenAvailable()
    {
        var root = Directory.CreateTempSubdirectory("静音测试 ");
        try
        {
            var path = Path.Combine(root.FullName, "静音.wav");
            var lossless = Path.Combine(root.FullName, "静音.m4a");
            using (var file = new WaveFileWriter(path, new WaveFormat(44100, 16, 2)))
                file.Write(new byte[44100 * 4], 0, 44100 * 4);
            using (var converter = Process.Start(new ProcessStartInfo("/usr/bin/afconvert")
            {
                ArgumentList = { "-f", "m4af", "-d", "alac", path, lossless },
                UseShellExecute = false
            })!)
            {
                await converter.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, converter.ExitCode);
            }
            var audio = MacAudio.Create();
            using (var decoded = audio.OpenTrack(lossless))
            {
                Assert.Equal(WaveFormatEncoding.IeeeFloat, decoded.WaveFormat.Encoding);
                Assert.Equal(44100, decoded.WaveFormat.SampleRate);
                Assert.Equal(2, decoded.WaveFormat.Channels);
                Assert.Equal(44100 * 8, decoded.Length);
                decoded.Position = 44000 * 8;
                byte[] data = new byte[2048];
                Assert.Equal(800, decoded.Read(data, 0, data.Length));
                Assert.All(data.Take(800), b => Assert.Equal(0, b));
                Assert.Equal(0, decoded.Read(data, 0, data.Length));
            }
            output.WriteLine("PASS AudioToolbox ALAC, stereo Float32, seek, final partial read and EOF");
            var address = new Address { Selector = 0x644f7574, Scope = 0x676c6f62 }; // dOut, glob
            uint length = sizeof(uint);
            Assert.Equal(0, AudioObjectGetPropertyData(1, in address, 0, 0, ref length, out uint device));
            if (device == 0)
            {
                output.WriteLine("LIMITED No default macOS audio device, queue not tested");
                return;
            }
            using var queue = Assert.IsType<QueuedAudioOutput>(audio).CreateDevice(44100, 2);
            for (int round = 0; round < 2; round++)
            {
                for (int i = 0; i < 4; i++) queue.Enqueue(new float[4410 * 2], 4410);
                Assert.Equal(17640, queue.QueuedFrames);
                queue.SetPaused(false);
                queue.SetPaused(true);
                queue.SetPaused(false);
                Assert.True(SpinWait.SpinUntil(() => queue.QueuedFrames == 0, TimeSpan.FromSeconds(5)));
                queue.Clear();
                Assert.Equal(0, queue.QueuedFrames);
            }
            output.WriteLine("PASS AudioQueue pause, resume, buffer return, clear and reopen");
        }
        finally { root.Delete(true); }
    }
}
