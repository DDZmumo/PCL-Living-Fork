// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using fNbt;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core.VoxelEngine;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WorldPreviewAccelerationTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("pcllf-render-");
    public void Dispose() => scratch.Delete(true);

    private WorldPreviewSession Open()
    {
        var file = Path.Combine(scratch.FullName, "stone.schem");
        new NbtFile(new NbtCompound("") { new NbtCompound("Schematic")
        {
            new NbtInt("Version", 3), new NbtShort("Width", 1), new NbtShort("Height", 1), new NbtShort("Length", 1),
            new NbtCompound("Blocks")
            {
                new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1) },
                new NbtByteArray("Data", [1])
            }
        }}).SaveToFile(file, NbtCompression.GZip);
        return WorldPreviewSession.OpenSchematic(file, default);
    }

    private sealed class Fixture(Action<CancellationToken> draw) : IAcceleratedVoxelRenderer
    {
        public string Name => "Fixture";
        public int Disposed { get; private set; }
        public bool Truncate { get; init; }
        public VoxelFrame Render(IVoxelVolume volume, FrameView view, double scale, VoxelQuality quality,
            IVoxelBackground? background, CancellationToken token)
        {
            Assert.Equal(0, Disposed);
            draw(token);
            return Truncate ? new VoxelFrame([], view.Width, view.Height) :
                VoxelRayRenderer.Shared.Render(volume, view, scale, quality, background, token);
        }
        public void Dispose() => Disposed++;
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("unsupported")]
    [InlineData("truncated")]
    [InlineData("initialization")]
    public async Task FailedDeviceRendersTheSameCameraOnCpuOncePerSession(string failure)
    {
        using var source = Open();
        var view = source.Initial(141, 92).Look(36, 9);
        var reference = await source.RenderAsync(view, default);
        var pick = source.Probe(view, .5, .5, default);
        Assert.NotNull(pick);
        var device = new Fixture(_ =>
        {
            if (failure == "removed") throw new COMException("DXGI_ERROR_DEVICE_REMOVED", unchecked((int)0x887A0005));
            if (failure == "unsupported") throw new NotSupportedException("fixture budget");
        }) { Truncate = failure == "truncated" };
        int attempts = 0;
        source.ConfigureVoxelRenderer(() =>
        {
            attempts++;
            if (failure == "initialization") throw new DllNotFoundException();
            return device;
        });
        for (int i = 0; i < 2; i++)
        {
            var result = await source.RenderAsync(view, default);
            Assert.Equal("CPU", result.Renderer);
            Assert.Contains(failure switch
            {
                "removed" => "887A0005", "unsupported" => "fixture budget",
                "initialization" => "DllNotFoundException", _ => "InvalidDataException"
            }, result.FallbackReason);
            Assert.Equal(reference.Pixels, result.Pixels);
            Assert.Equal(reference.Detail, result.Detail);
            Assert.Equal(pick, source.Probe(view, .5, .5, default));
        }
        Assert.Equal(1, attempts);
        Assert.Equal(failure == "initialization" ? 0 : 1, device.Disposed);
    }

    [Fact]
    public async Task CancelAndPauseDrainTheDrawBeforeReleaseAndAllowResume()
    {
        using var source = Open();
        var view = source.Initial(96, 72);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new Fixture(token =>
        {
            started.SetResult();
            if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            token.ThrowIfCancellationRequested();
        });
        var resumed = new Fixture(_ => { });
        int devices = 0;
        source.ConfigureVoxelRenderer(() => ++devices == 1 ? blocked : resumed);
        Assert.Equal(0, devices);
        using var cancel = new CancellationTokenSource();
        var draw = Task.Run(() => source.RenderAsync(view, cancel.Token));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var release = Task.Run(source.ReleaseVoxelResources);
        Assert.Equal(0, blocked.Disposed);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draw);
        await release.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, blocked.Disposed);
        Assert.Null(source.Probe(view, .5, .5, default));
        var frame = await source.RenderAsync(view, default);
        Assert.Equal("Fixture", frame.Renderer);
        Assert.Null(frame.FallbackReason);
        Assert.False(frame.Empty);
        Assert.Equal(2, devices);
        source.Dispose();
        source.ReleaseVoxelResources();
        Assert.Equal(1, resumed.Disposed);
        Assert.Throws<ObjectDisposedException>(() => source.ConfigureVoxelRenderer(null));
    }
}
