// The full-viewport vertical gradient the D3D11 path clears the background with: the same rows
// Renderer.FillBackground paints on the software path, as a pixel shader. The UNORM target stores
// the sRGB value the shader returns, so both backends land on the same bytes.
//
// Like the resolve passes it binds only the renderer's own target (and clears its depth), writes
// no depth, and draws a covering triangle from the vertex id alone.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BkCad.ThreeD.Render;

[StructLayout(LayoutKind.Sequential)]
internal struct GpuGradientConst
{
    public Vector4 Top;      // sRGB 0..1
    public Vector4 Bottom;   // sRGB 0..1
    public Vector4 Size;     // x: target height in pixels

    public const int SizeBytes = 48;
}

internal sealed unsafe class GpuGradientPass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            float4 uTop;
            float4 uBottom;
            float4 uSize;   // x: target height in pixels
        };

        struct PIn
        {
            float4 pos : SV_Position;
        };

        PIn VS_QUAD(uint id : SV_VertexID)
        {
            PIn o;
            o.pos = float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.0, 1.0);
            return o;
        }

        // Row y blends top to bottom by y / (height - 1); the pixel centre sits at y + 0.5, so the
        // row index is pos.y - 0.5.
        float4 PS_GRAD(PIn i) : SV_Target
        {
            float t = saturate((i.pos.y - 0.5) / max(uSize.x - 1.0, 1.0));
            return float4(lerp(uTop.rgb, uBottom.rgb, t), 1.0);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState noDepth;

    public GpuGradientPass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_QUAD", "gradient.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_GRAD", "gradient.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        consts = device.CreateBuffer(GpuGradientConst.SizeBytes, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            DepthClipEnable = false,
            ScissorEnable = false,
        });
        noDepth = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false,
            DepthWriteMask = DepthWriteMask.Zero,
            StencilEnable = false,
        });
    }

    /// <summary>Fills the device's target with the vertical gradient and resets its depth to the far value.</summary>
    public void Fill(GpuDevice gpu, double[] top, double[] bottom)
    {
        var ctx = gpu.Context;
        var c = new GpuGradientConst
        {
            Top = new Vector4((float)top[0], (float)top[1], (float)top[2], 1f),
            Bottom = new Vector4((float)bottom[0], (float)bottom[1], (float)bottom[2], 1f),
            Size = new Vector4(gpu.Height, 0, 0, 0),
        };
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuGradientConst, byte>(ref c), GpuGradientConst.SizeBytes));

        ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.Depth);
        ctx.ClearDepthStencilView(gpu.Depth, DepthStencilClearFlags.Depth, 1f, 0);
        ctx.OMSetDepthStencilState(noDepth, 0);
        ctx.OMSetBlendState(null);
        ctx.RSSetState(raster);
        ctx.RSSetViewport(new Vortice.Mathematics.Viewport
        {
            X = 0, Y = 0, Width = gpu.Width, Height = gpu.Height, MinDepth = 0, MaxDepth = 1,
        });
        ctx.IASetInputLayout(null!);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs, null, 0);
        ctx.PSSetShader(ps, null, 0);
        ctx.VSSetConstantBuffer(0, consts);
        ctx.PSSetConstantBuffer(0, consts);
        ctx.Draw(3, 0);
    }

    public void Dispose()
    {
        vs.Dispose();
        ps.Dispose();
        consts.Dispose();
        raster.Dispose();
        noDepth.Dispose();
    }
}
