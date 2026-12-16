// The tail of a composited GPU frame: supersampling and interactive smoothing as pixel shaders. Both
// read the raster target and write the output-size target, so a frame that needs no software overlay
// moves one small buffer across the bus instead of two large ones.
//
// The maths is Renderer.SuperSample's and Renderer.Fxaa's, moved rather than rederived, because the
// look those passes produce is the one that was approved: the same box of samples for the filter, the
// same luma thresholds, corner-derived direction and six-tap estimate for the smoothing. Two things
// cannot move exactly: the CPU sums integers and truncates (r + n/2) / n, which a float sum rounds to
// nearest, and its bilinear taps weigh in double precision where the sampler's weights are fixed point.
// Both land inside one 8-bit step, which is what the A/B test allows for.
//
// The passes are bound to the resolve target with no depth buffer, so they cannot disturb the device's
// depth that the software passes read back, and they read the raster target only while it is not bound
// as a render target themselves.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BkCad.ThreeD.Render;

/// <summary>The raster target's size and its reciprocals: the only thing either filter needs, since
/// both are driven by the pixel's own position in the target they are writing.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuResolveConst
{
    public Vector4 Src;   // w, h, 1/w, 1/h

    public const int Size = 16;
}

internal sealed unsafe class GpuResolvePass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            float4 uSrc;   // raster width, height, and their reciprocals
        };

        Texture2D<float4> uTex : register(t0);
        SamplerState uPt : register(s0);
        SamplerState uLin : register(s1);

        struct PIn
        {
            float4 pos : SV_Position;
        };

        // One triangle that covers the viewport, from its vertex id alone: these passes have no
        // geometry to bind. SV_Position is the pixel centre in the target being written, which is the
        // same top-down row order the CPU's arrays use.
        PIn VS_QUAD(uint id : SV_VertexID)
        {
            PIn o;
            o.pos = float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.0, 1.0);
            return o;
        }

        // Renderer.Downsample's box, written out for the one factor above 1 that exists: SuperSample
        // clamps to 2, so a block is four texels and the average is exact rather than looped.
        float4 PS_BOX(PIn i) : SV_Target
        {
            int2 o = int2(i.pos.xy) * 2;
            float3 sum = uTex.SampleLevel(uPt, (float2(o) + 0.5) * uSrc.zw, 0).rgb
                       + uTex.SampleLevel(uPt, (float2(o + int2(1, 0)) + 0.5) * uSrc.zw, 0).rgb
                       + uTex.SampleLevel(uPt, (float2(o + int2(0, 1)) + 0.5) * uSrc.zw, 0).rgb
                       + uTex.SampleLevel(uPt, (float2(o + int2(1, 1)) + 0.5) * uSrc.zw, 0).rgb;
            return float4(sum * 0.25, 1.0);
        }

        // Renderer.FxaaRow, tap for tap: the luma of the cross, the threshold that leaves a pixel
        // alone, the direction from the corner contrast, and the short and long taps along it.
        float Luma(float3 c) { return 0.299 * c.r + 0.587 * c.g + 0.114 * c.b; }

        float3 Point(int2 p, float2 inv) { return uTex.SampleLevel(uPt, (float2(p) + 0.5) * inv, 0).rgb; }

        // SampleBilinear's centre coordinates map onto a texcoord without the half-texel offset, and
        // clamped addressing is its index clamping at both borders.
        float3 Tap(float2 c, float2 inv) { return uTex.SampleLevel(uLin, c * inv, 0).rgb; }

        float4 PS_FXAA(PIn i) : SV_Target
        {
            int2 p = int2(i.pos.xy);
            float2 inv = uSrc.zw;
            float3 m = Point(p, inv);
            float lumaM = Luma(m);
            float lumaNW = Luma(Point(p + int2(-1, -1), inv));
            float lumaNE = Luma(Point(p + int2(1, -1), inv));
            float lumaSW = Luma(Point(p + int2(-1, 1), inv));
            float lumaSE = Luma(Point(p + int2(1, 1), inv));
            float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
            float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
            if (lumaMax - lumaMin < max(0.0312, lumaMax * 0.125)) return float4(m, 1.0);

            float dirX = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
            float dirY = (lumaNW + lumaSW) - (lumaNE + lumaSE);
            float dirReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
            float rcpDirMin = 1.0 / (min(abs(dirX), abs(dirY)) + dirReduce);
            dirX = clamp(dirX * rcpDirMin, -8.0, 8.0);
            dirY = clamp(dirY * rcpDirMin, -8.0, 8.0);

            float2 c = float2(p) + 0.5;
            float2 d = float2(dirX, dirY);
            // near and far, not short and long: those two are reserved words and the parser reads the
            // prefix, then trips over the digit.
            float3 near0 = Tap(c - d / 6.0, inv);
            float3 near1 = Tap(c + d / 6.0, inv);
            float3 a = 0.5 * (near0 + near1);
            float3 far0 = Tap(c - d * 0.5, inv);
            float3 far1 = Tap(c + d * 0.5, inv);
            float3 b = 0.5 * a + 0.25 * (far0 + far1);
            float lumaB = Luma(b);
            return lumaB < lumaMin || lumaB > lumaMax ? float4(a, 1.0) : float4(b, 1.0);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader box;
    private readonly ID3D11PixelShader fxaa;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState noDepth;
    private readonly ID3D11SamplerState[] samplers;

    public GpuResolvePass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_QUAD", "resolve.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var boxCode = Compiler.Compile(Hlsl, "PS_BOX", "resolve.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        var fxaaCode = Compiler.Compile(Hlsl, "PS_FXAA", "resolve.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        box = device.CreatePixelShader(boxCode.Span);
        fxaa = device.CreatePixelShader(fxaaCode.Span);
        consts = device.CreateBuffer(GpuResolveConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            // The covering triangle's winding depends on an axis the CPU's rasteriser never had to
            // think about, so nothing is culled.
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            DepthClipEnable = false,
            ScissorEnable = false,
        });
        // A full-screen filter reads colour and writes colour; the frame's depth is the face pass'.
        noDepth = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false,
            DepthWriteMask = DepthWriteMask.Zero,
            StencilEnable = false,
        });
        samplers = new[] { gpu.Point, gpu.Linear };
    }

    /// <summary>Box-filters the raster target into the resolve target at half its linear size, which is
    /// what the renderer's only supersampling factor above 1 means for a finished-shading frame.</summary>
    public void Box(GpuDevice gpu) => Draw(gpu, box);

    /// <summary>Smooths the raster target into the resolve target at its own size: an interactive frame
    /// is already at 1x, so this pass is the whole remaining tail of it.</summary>
    public void Fxaa(GpuDevice gpu) => Draw(gpu, fxaa);

    private void Draw(GpuDevice gpu, ID3D11PixelShader ps)
    {
        var ctx = gpu.Context;
        var (sw, sh) = (gpu.Width, gpu.Height);
        var (dw, dh) = (gpu.ResolveWidth, gpu.ResolveHeight);
        var c = new GpuResolveConst { Src = new Vector4(sw, sh, 1f / sw, 1f / sh) };
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuResolveConst, byte>(ref c), GpuResolveConst.Size));

        // No depth view bound: the resolve target has none, and the frame's stays untouched.
        ctx.OMSetRenderTargets(gpu.ResolveView, null!);
        ctx.OMSetDepthStencilState(noDepth, 0);
        ctx.OMSetBlendState(null);
        ctx.RSSetState(raster);
        ctx.RSSetViewport(new Vortice.Mathematics.Viewport
        {
            X = 0, Y = 0, Width = dw, Height = dh, MinDepth = 0, MaxDepth = 1,
        });
        ctx.IASetInputLayout(null!);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs, null, 0);
        ctx.PSSetShader(ps, null, 0);
        ctx.VSSetConstantBuffer(0, consts);
        ctx.PSSetConstantBuffer(0, consts);
        ctx.PSSetShaderResource(0, gpu.SourceSrv);
        ctx.PSSetSamplers(0, samplers);
        ctx.Draw(3, 0);
    }

    public void Dispose()
    {
        vs.Dispose();
        box.Dispose();
        fxaa.Dispose();
        consts.Dispose();
        raster.Dispose();
        noDepth.Dispose();
    }
}
