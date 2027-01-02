// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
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

    private sealed class UploadRecorder : IAcceleratedVoxelRenderer, IVoxelDrawTarget
    {
        private readonly VoxelSceneCompiler compiler;
        public UploadRecorder() => compiler = new(this);
        public string Name => "Recorder";
        public int[] Uploads { get; } = new int[8];
        public void Upload(int slot, ReadOnlySpan<int> values) => Uploads[slot]++;
        public void Draw(int width, int height, ReadOnlySpan<int> parameters) { }
        public void Dispose() { }
        public VoxelFrame Render(IVoxelVolume volume, FrameView view, double scale, VoxelQuality quality,
            IVoxelBackground? background, CancellationToken token)
        {
            compiler.Draw(volume, view, view.Width, view.Height, quality, background, token);
            return VoxelRayRenderer.Shared.Render(volume, view, scale, quality, background, token);
        }
    }

    [Fact]
    public async Task PanningAndReloadingOverlayColumnsReuseMaterialAndTextureUploads()
    {
        new NbtFile(new NbtCompound("") { new NbtCompound("Data")
        {
            new NbtLong("RandomSeed", 42), new NbtInt("DataVersion", 3105)
        }}).SaveToFile(Path.Combine(scratch.FullName, "level.dat"), NbtCompression.GZip);
        // Separate batches well beyond this camera's two-chunk loading radius.
        var region = new byte[6 * 4096];
        for (int n = 0; n < 4; n++)
        {
            int x = n * 8, sector = n + 2;
            var chunk = new NbtFile(new NbtCompound("")
            {
                new NbtInt("xPos", x), new NbtInt("zPos", 0), new NbtInt("yPos", -4),
                new NbtList("sections", [new NbtCompound
                {
                    new NbtByte("Y", 4), new NbtCompound("block_states")
                    {
                        new NbtList("palette", [new NbtCompound { new NbtString("Name", "minecraft:stone") }])
                    }
                }]),
                new NbtInt("DataVersion", 3105), new NbtString("Status", "minecraft:full")
            }).SaveToBuffer(NbtCompression.ZLib);
            region[4 * x + 2] = (byte)sector;
            region[4 * x + 3] = 1;
            BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(sector * 4096), chunk.Length + 1);
            region[sector * 4096 + 4] = 2;
            chunk.CopyTo(region, sector * 4096 + 5);
        }
        File.WriteAllBytes(Path.Combine(scratch.CreateSubdirectory("region").FullName, "r.0.0.mca"), region);
        using var source = WorldPreviewSession.OpenSave(scratch.FullName, default);
        var recorder = new UploadRecorder();
        source.ConfigureVoxelRenderer(() => recorder);
        async Task Render(int n, bool overlay)
        {
            var camera = new WorldView(n * 128 + 8, 8, .08, 64, 48, ThreeD: true) { SeedOverlay = overlay };
            var result = await source.RenderAsync(camera, default);
            Assert.Equal("Recorder", result.Renderer);
            Assert.False(result.Empty);
            Assert.Equal("minecraft:stone", source.Probe(camera, .5, .5, default)?.Block);
        }
        for (int i = 0; i < 4; i++) await Render(i, false);
        Assert.Equal(4, recorder.Uploads[0]); // distinct volume uploads
        Assert.Equal(1, recorder.Uploads[2]); // one material table
        Assert.Equal(1, recorder.Uploads[3]); // one texture table
        if (!source.CanOverlaySeed) return;
        await Render(0, true);
        int materials = recorder.Uploads[2], textures = recorder.Uploads[3];
        for (int i = 0; i < 6; i++) await Render(0, i % 2 == 1);
        Assert.Equal(11, recorder.Uploads[0]);
        Assert.Equal(materials, recorder.Uploads[2]);
        Assert.Equal(textures, recorder.Uploads[3]);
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
