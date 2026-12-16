// Tests of the D3D11 seam: tier selection, the offscreen target and the BGRA readback layout the
// host paints. The triangle case is the pipeline proof — it binds real shaders and asserts all four
// corners, so a wrong row pitch or a flipped row order cannot pass.

using BkCad.ThreeD.Render;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BkCad.ThreeD.Tests;

public class GpuTests
{
    private const string Solid = """
        cbuffer U : register(b0) { float2 res; float2 _pad; };
        float4 VS(uint id : SV_VertexID) : SV_Position
        {
            float2 p = float2(id == 1 ? -3.0 : 1.0, id == 2 ? -3.0 : 1.0);
            return float4(p, 0.5, 1.0);
        }
        float4 PS(float4 sp : SV_Position) : SV_Target
        {
            float2 uv = sp.xy / res;
            return float4(step(0.5, uv.x), step(0.5, uv.y), 0.5, 1.0);
        }
        """;

    [Fact]
    public void TriesTheHardwareAdapterAndFallsBackToWarp()
    {
        using var gpu = GpuDevice.TryCreate(64, 48);
        Assert.NotNull(gpu);
        Assert.InRange(gpu!.Tier, GpuTier.Warp, GpuTier.Hardware);
        Assert.Equal(64, gpu.Width);
        Assert.Equal(48, gpu.Height);
    }

    [Fact]
    public void ClearAndReadbackMatchTheCpuPixelLayout()
    {
        using var gpu = GpuDevice.TryCreate(40, 24, GpuTier.Warp)!;
        // The default theme background, in the 0xAARRGGBB packing Renderer.Pixels documents.
        gpu.Clear(0.906, 0.918, 0.933);
        var pixels = new uint[gpu.Width * gpu.Height];
        gpu.Readback(pixels);
        Assert.All(pixels, p => Assert.Equal(0xFFE7EAEEu, p));
    }

    [Fact]
    public void ResizeReallocatesTheTargetItReadsBack()
    {
        using var gpu = GpuDevice.TryCreate(16, 16, GpuTier.Warp)!;
        gpu.Resize(33, 17);
        Assert.Equal(33, gpu.Width);
        Assert.Equal(17, gpu.Height);
        gpu.Clear(1, 0, 0);
        var pixels = new uint[33 * 17];
        gpu.Readback(pixels);
        Assert.All(pixels, p => Assert.Equal(0xFFFF0000u, p));
    }

    [Fact]
    public void ReadbackRejectsABufferSmallerThanTheTarget()
    {
        using var gpu = GpuDevice.TryCreate(20, 10, GpuTier.Warp)!;
        Assert.Throws<ArgumentException>(() => gpu.Readback(new uint[199]));
    }

    [Theory]
    [InlineData("warp")]
    [InlineData("hardware")]
    public void DrawnTriangleReadsBackAtEveryCorner(string tier)
    {
        var want = tier == "hardware" ? GpuTier.Hardware : GpuTier.Warp;
        var gpu = GpuDevice.TryCreate(64, 64, want);
        if (gpu is null) return;
        using (gpu)
        {
            var device = gpu.Device;
            var ctx = gpu.Context;
            var vs = device.CreateVertexShader(Compiler.Compile(Solid, "VS", "gpu.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None).Span);
            var ps = device.CreatePixelShader(Compiler.Compile(Solid, "PS", "gpu.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None).Span);
            var cb = device.CreateBuffer(
                new ReadOnlySpan<float>(new float[] { 64, 64, 0, 0 }),
                BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
            var rsd = new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                FrontCounterClockwise = false,
                DepthClipEnable = true,
            };

            ctx.OMSetRenderTargets(gpu.RenderTarget, null);
            ctx.RSSetState(device.CreateRasterizerState(rsd));
            ctx.RSSetViewport(new Vortice.Mathematics.Viewport { X = 0, Y = 0, Width = 64, Height = 64, MinDepth = 0, MaxDepth = 1 });
            ctx.IASetInputLayout(null!);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(vs, null, 0);
            ctx.PSSetShader(ps, null, 0);
            ctx.VSSetConstantBuffer(0, cb);
            ctx.PSSetConstantBuffer(0, cb);
            ctx.ClearRenderTargetView(gpu.RenderTarget, new Vortice.Mathematics.Color4(0, 0, 0, 1));
            ctx.Draw(3, 0);
            ctx.Flush();

            var pixels = new uint[64 * 64];
            gpu.Readback(pixels);
            // Blue holds 0.5 throughout, so only the red/green halves may differ: that is the byte order.
            Assert.Equal(0xFF000080u, pixels[0]);              // top left
            Assert.Equal(0xFFFF0080u, pixels[63]);              // top right
            Assert.Equal(0xFF00FF80u, pixels[63 * 64]);         // bottom left
            Assert.Equal(0xFFFFFF80u, pixels[64 * 64 - 1]);     // bottom right
        }
    }
}
