// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;
using SchematicKit;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class PortableBlockShapeTests
{
    private static readonly VoxelTexture Top = VoxelTexture.Solid(0xff0000);
    private static readonly VoxelTexture Bottom = VoxelTexture.Solid(0x00ff00);
    private static readonly VoxelTexture Side = VoxelTexture.Solid(0x0000ff);

    private static RayTriangle[] Shape(string name, string? props = null) =>
        PortableBlockShapes.RayFallback(new(name, props), Top, Bottom, Side);

    private static BoundedVoxelVolume Scene(string name, string? props = null)
    {
        var material = new VoxelMaterial(new(name, props), Top, Bottom, Side, Shape(name, props),
            PortableBlockShapes.RayOpaque(name, props, null));
        return new(1, 1, 1, [BoundedVoxelVolume.BlockEntry.From(0, 0, 0, 0, 1)], [null, material], default);
    }

    private static float? Height(BoundedVoxelVolume scene, float x, float z, bool fromBelow = false)
    {
        VoxelRayRenderer.Trace(scene, new(x, fromBelow ? -1 : 2, z), fromBelow ? Vector3.UnitY : -Vector3.UnitY,
            0, 0, 0, true, new(false, false, false), null, out var hit);
        return hit?.Position.Y;
    }

    [Theory]
    [InlineData("minecraft:stone", null, true)]
    [InlineData("minecraft:water", null, false)]
    [InlineData("lava", null, false)]
    [InlineData("oak_leaves", null, false)]
    [InlineData("blue_stained_glass", null, false)]
    [InlineData("piston_head", null, true)]
    [InlineData("oak_slab", "type=double", true)]
    [InlineData("decor:limestone_slab", "HALF = DOUBLE", true)]
    public void CubePathDoesNotImplyOcclusion(string id, string? props, bool opaque)
    {
        Assert.Empty(Shape(id, props));
        Assert.Equal(opaque, PortableBlockShapes.RayOpaque(id, props, null));
    }

    [Fact]
    public void ModelOverridesShapeButNotTransparency()
    {
        var cube = new BlockModel { IsFullCube = true };
        Assert.True(PortableBlockShapes.RayOpaque("oak_stairs", null, cube));
        Assert.False(PortableBlockShapes.RayOpaque("glass", null, cube));
        Assert.False(PortableBlockShapes.RayOpaque("stone", null, new BlockModel { IsFullCube = false }));
        Assert.Empty(Shape("minecraft:bubble_column"));
    }

    [Fact]
    public void UpperSlabPreservesFaceTexturesAndUvOrientation()
    {
        var shape = Shape("minecraft:oak_slab", "waterlogged=false, type=top");
        Assert.Equal(12, shape.Length);
        for (int i = 0; i < shape.Length; i += 2)
        {
            var texture = i < 8 ? Side : i == 8 ? Top : Bottom;
            Assert.Same(texture, shape[i].Texture);
            Assert.Same(texture, shape[i + 1].Texture);
            Assert.Equal(Vector2.Zero, shape[i].Uv);
            Assert.Equal(Vector2.UnitX, shape[i].U);
            Assert.Equal(Vector2.One, shape[i].V);
            Assert.Equal(Vector2.One, shape[i + 1].U);
            Assert.Equal(Vector2.UnitY, shape[i + 1].V);
        }
        Assert.Equal(new Vector3(0, 1, 0), shape[8].A);
        Assert.Equal(new Vector3(0, .5f, 1), shape[10].A);
        var scene = Scene("oak_slab", "half=top");
        Assert.Equal(.5f, Height(scene, .25f, .75f, fromBelow: true));
        VoxelRayRenderer.Trace(scene, new(-1, .25f, .5f), Vector3.UnitX, 0, 0, 0, true,
            new(false, false, false), null, out var hit);
        Assert.Null(hit);
    }

    [Theory]
    [InlineData("layers=invalid", .125f)]
    [InlineData("layers=0", .125f)]
    [InlineData("layers=5", .625f)]
    [InlineData("layers=8", 1f)]
    [InlineData("layers=12", 1f)]
    public void OnlyFullDepthSnowOccludes(string props, float depth)
    {
        Assert.Equal(depth, Height(Scene("minecraft:snow", props), .25f, .75f));
        Assert.Equal(depth == 1, PortableBlockShapes.RayOpaque("snow", props, null));
    }

    [Fact]
    public void CornerStairsUseTheCorrectQuarterWhenInverted()
    {
        var outer = Scene("oak_stairs", "facing=east,shape=outer_left");
        Assert.Equal(1f, Height(outer, .75f, .25f));
        Assert.Equal(.5f, Height(outer, .75f, .75f));
        var inner = Scene("oak_stairs", "half=top,facing=east,shape=inner_left");
        Assert.Equal(0f, Height(inner, .25f, .25f, fromBelow: true));
        Assert.Equal(.5f, Height(inner, .25f, .75f, fromBelow: true));
        Assert.Equal(0f, Height(inner, .75f, .75f, fromBelow: true));
    }

    [Fact]
    public void HingeAndSignRotationChangePickableArea()
    {
        var left = Scene("oak_door", "facing=north,open=true,hinge=left");
        var right = Scene("oak_door", "facing=north,open=true,hinge=right");
        Assert.Equal(1f, Height(left, .1f, .5f));
        Assert.Null(Height(right, .1f, .5f));
        Assert.Equal(1f, Height(right, .9f, .5f));
        Assert.Null(Height(Scene("oak_sign"), .5f, .8f));
        Assert.Equal(1f, Height(Scene("oak_sign", "rotation=4"), .5f, .8f));
        Assert.Equal(.75f, Height(Scene("oak_wall_sign", "facing=east"), .04f, .5f));
    }

    [Fact]
    public void FenceAndWallArmsRequireExplicitConnections()
    {
        var fence = Scene("oak_fence", "east=true,west=false");
        Assert.Equal(.9375f, Height(fence, .9f, .5f));
        Assert.Null(Height(fence, .1f, .5f));
        Assert.Null(Height(fence, .5f, .1f));
        var wall = Scene("stone_wall", "up=false,east=low,west=tall,north=none");
        Assert.Equal(.875f, Height(wall, .9f, .5f));
        Assert.Equal(1f, Height(wall, .1f, .5f));
        Assert.Null(Height(Scene("oak_fence_gate", "open=true"), .5f, .5f));
        Assert.Equal(1f, Height(Scene("oak_fence_gate", "open=false"), .5f, .5f));
    }

    [Fact]
    public void CrossedPlantPlanesAndPottedPlantsAreDistinct()
    {
        var plant = Shape("oak_sapling");
        Assert.Equal(4, plant.Length);
        Assert.All(plant, triangle => Assert.Same(Side, triangle.Texture));
        Assert.Null(Height(Scene("oak_sapling"), .4f, .4f));
        var pot = Scene("potted_oak_sapling");
        Assert.Equal(.375f, Height(pot, .4f, .4f));
        Assert.Null(Height(pot, .1f, .1f));
    }
}
