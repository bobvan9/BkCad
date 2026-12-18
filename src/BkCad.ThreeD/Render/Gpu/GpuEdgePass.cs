// The D3D11 edge overlay: the analytic BRep edges that the shaded styles draw over the faces.
//
// Renderer.DrawSegs expands every segment into two triangles in clip space, offsets the corners by
// half the device line width along and across the projected direction, moves the endpoints towards
// the viewer by the edge's pull distance (the mesh's chord tolerance for curved geometry, zero for
// an edge that is drawn exactly) and then rasterises it with screen-linear barycentrics
// and a hard fill rule. That is exactly what fixed-function rasterisation does, so this pass rebuilds
// the same four corners in the vertex shader from the segment's two world endpoints — no CPU
// geometry per frame — and the pixel shader only encodes the colour, because the line's coverage is
// the quad's own area.
//
// The corners are generated from SV_VertexID (six vertices per segment, no input assembly) and the
// per-segment colour and pull distance come from a structured buffer the renderer fills, so a
// camera move uploads neither the segments nor the colours. The colours themselves are resolved on
// the CPU per segment rather than in the shader: they are a few thousand lookups against a frame's
// millions of pixels, and it keeps the state rules next to the rasteriser's copies of them.
//
// Deliberate differences from DrawSegs, none of which the two styles this pass serves can reach:
// the dash pattern stays on the CPU (only line batches are dashed), and per-segment colours are not
// read because only line batches use them. The section discard is here, because a sectioned body
// still wants its cut outline from the same quad expansion, with the plane turned off for it.

using System.Numerics;
using System.Runtime.CompilerServices;
using Vortice.D3DCompiler;
using System.Runtime.InteropServices;
using BkCad.ThreeD.Kernel;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BkCad.ThreeD.Render;

/// <summary>The per-frame constants of the edge pass: the projection and the line's device metrics.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuEdgeConst
{
    public fixed float Vp[16];
    /// <summary>Half width, half height and the line width in device pixels.</summary>
    public Vector4 Screen;
    /// <summary>The section plane in world space, and whether it is active at all.</summary>
    public Vector4 Clip;
    public Vector4 Active;
    /// <summary>The pull towards the viewer: xyz the unit ortho shift direction, w the fallback distance in world units.</summary>
    public Vector4 Pull;
    /// <summary>xyz: the eye the perspective pull moves towards; w: 1 when the camera is perspective.</summary>
    public Vector4 Eye;

    public const int Size = 144;

    public static GpuEdgeConst From(Camera camera, int width, int height, double lineWidth, double pull, double[]? clip)
    {
        var c = new GpuEdgeConst();
        var m = camera.ViewProj();
        for (var i = 0; i < 16; i++) c.Vp[i] = (float)m[i];
        c.Screen = new Vector4(width / 2f, height / 2f, (float)lineWidth, 0f);
        c.Clip = clip != null ? new Vector4((float)clip[0], (float)clip[1], (float)clip[2], (float)clip[3]) : Vector4.Zero;
        c.Active = clip != null ? Vector4.One : Vector4.Zero;
        var back = camera.Back;
        c.Pull = new Vector4((float)back.X, (float)back.Y, (float)back.Z, (float)pull);
        var eye = camera.Eye;
        c.Eye = new Vector4((float)eye.X, (float)eye.Y, (float)eye.Z, camera.Ortho ? 0f : 1f);
        return c;
    }
}

internal sealed unsafe class GpuEdgePass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            // The view-projection as the four column groups BkCad stores, see GpuTypes.
            float4 q0, q1, q2, q3;
            float4 uScreen;      // half width, half height, device line width
            float4 uClip;        // section plane in world space
            float4 uActive;      // x: 1 when a section plane cuts this line set
            float4 uPull;        // xyz: unit ortho pull direction; w: pull distance for segments without their own
            float4 uEye;         // xyz: eye position for the perspective pull; w: 1 when perspective
        };

        StructuredBuffer<float4> uSegs : register(t0);   // two records per segment: A.xyz, B.xyz; A.w the pull distance, <0 for uPull.w
        StructuredBuffer<float4> uCols : register(t1);   // per segment: linear rgb, alpha (0 depth only, <0 hidden)

        float4 MulColumns(float4 w, float4 g0, float4 g1, float4 g2, float4 g3)
        {
            return float4(
                dot(w, float4(g0.x, g1.x, g2.x, g3.x)),
                dot(w, float4(g0.y, g1.y, g2.y, g3.y)),
                dot(w, float4(g0.z, g1.z, g2.z, g3.z)),
                dot(w, float4(g0.w, g1.w, g2.w, g3.w)));
        }

        struct VOut
        {
            float4 pos : SV_Position;
            float3 wp : WORLDPOS;
            nointerpolation float4 col : COLOR;
        };

        // The four corners Renderer.DrawSegs builds are (0,-1), (0,+1), (1,-1), (1,+1) in
        // (along the segment, across it), drawn as the triangles (0,1,2) and (2,1,3).
        VOut VS_MAIN(uint vid : SV_VertexID)
        {
            VOut o;
            uint seg = vid / 6;
            uint k = vid % 6;
            uint c = k < 3 ? k : (k == 3 ? 2 : (k == 4 ? 1 : 3));
            uint s = seg * 2;
            float4 pa = uSegs[s];
            float4 pb = uSegs[s + 1];
            // DrawSegs' pull towards the viewer: along the view axis for an ortho camera, where it
            // leaves the projection alone, or along each end's own view ray for a perspective one,
            // which does.
            float pl = pa.w < 0.0 ? uPull.w : pa.w;
            float3 sa = uPull.xyz * pl, sb = sa;
            if (uEye.w > 0.5)
            {
                float3 da = uEye.xyz - pa.xyz;
                float3 db = uEye.xyz - pb.xyz;
                sa = da * (pl * rsqrt(max(dot(da, da), 1e-24)));
                sb = db * (pl * rsqrt(max(dot(db, db), 1e-24)));
            }
            float4 ca = MulColumns(float4(pa.xyz + sa, 1.0), q0, q1, q2, q3);
            float4 cb = MulColumns(float4(pb.xyz + sb, 1.0), q0, q1, q2, q3);
            // DrawSegs skips a segment with an endpoint behind the camera; a collapsed triangle
            // covers nothing, which is the same result.
            if (ca.w <= 1e-9 || cb.w <= 1e-9) { o.pos = float4(0, 0, 0, 1); o.wp = 0; o.col = float4(0, 0, 0, -1); return o; }

            float halfW = uScreen.x, halfH = uScreen.y, wDev = uScreen.z;
            float sax = ca.x / ca.w * halfW, say = ca.y / ca.w * halfH;
            float sbx = cb.x / cb.w * halfW, sby = cb.y / cb.w * halfH;
            float dx = sbx - sax, dy = sby - say;
            float l = sqrt(dx * dx + dy * dy);
            float dirx = l > 1e-6 ? dx / l : 1;
            float diry = l > 1e-6 ? dy / l : 0;
            float along = c >= 2 ? 1.0 : 0.0;
            float side = (c & 1) == 0 ? -1.0 : 1.0;
            // Across the line by half its width, and past the end by half its width for a square cap.
            float ox = -diry * side * wDev * 0.5 + dirx * (along * 2 - 1) * wDev * 0.5;
            float oy = dirx * side * wDev * 0.5 + diry * (along * 2 - 1) * wDev * 0.5;
            float4 p = ca + (cb - ca) * along;
            p.x += ox / halfW * p.w;
            p.y += oy / halfH * p.w;
            // The GL clip range DrawSegs works in, mapped onto the rasteriser's 0..1 depth.
            o.pos = float4(p.x, p.y, 0.5 * (p.z + p.w), p.w);
            // DrawSegs' fragment test reads the world point at the screen sample, i.e. the segment
            // point the quad corner stands for interpolated the way the rasteriser's own barycentrics
            // do it, which is what a varying is.
            o.wp = lerp(pa.xyz, pb.xyz, along);
            o.col = uCols[seg];
            return o;
        }

        // Srgb.Encode: the target is an ordinary UNorm render target, and Renderer.Pack stores the
        // encoded byte, which is what the host paints and the tests compare.
        float Enc(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1.0 / 2.4) - 0.055;
        }

        float4 PS_MAIN(VOut i) : SV_Target
        {
            // A hidden edge neither shades nor writes depth, which is what Renderer.DrawMesh's skip
            // of STATE_HIDDEN means; an unselected edge in the shaded style has alpha 0 and still
            // writes depth, so it has to survive here to be blended over unchanged.
            if (i.col.a < 0.0) discard;
            // DrawSegs' clip test: the fragment's world point in front of the plane writes nothing.
            if (uActive.x > 0.5 && dot(i.wp, uClip.xyz) + uClip.w > 0.0) discard;
            return float4(Enc(i.col.r), Enc(i.col.g), Enc(i.col.b), i.col.a);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthState;
    private readonly ID3D11BlendState blend;
    private ID3D11Buffer? segBuf;
    private ID3D11ShaderResourceView? segView;
    private ID3D11Buffer? colBuf;
    private ID3D11ShaderResourceView? colView;
    private int segCap;
    private int colCap;
    private float[]? boundSegs;
    private float[]? boundPulls;
    private Vector4[] segScratch = Array.Empty<Vector4>();

    public GpuEdgePass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "edgepass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_MAIN", "edgepass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        consts = device.CreateBuffer((uint)GpuEdgeConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        // No slope-scaled bias here: DrawSegs carries its own depth in the corner position, and
        // DrawSoftware has already turned the polygon offset off by the time it reaches the overlay.
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            SlopeScaledDepthBias = 0f,
            DepthBias = 0,
            DepthClipEnable = true,
            ScissorEnable = false,
        });
        depthState = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunction.LessEqual,
            StencilEnable = false,
        });
        // Source alpha over destination, the same blend the rasteriser's ghost pass does on the
        // encoded bytes; the alpha channel keeps the target's byte, so the frame stays opaque.
        blend = device.CreateBlendState(
            new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.Zero, Blend.One));
    }

    /// <summary>Draws every segment of <paramref name="positions"/> with the colour of the matching
    /// record in <paramref name="cols"/> and the pull towards the viewer of the matching record in
    /// <paramref name="pulls"/> (null or short: the uniform <paramref name="constants"/> pull), over
    /// whatever the face pass left in the target. <paramref name="ghostDepth"/> runs the draw on the
    /// ghost pass' depth instead of the opaque one, which is what the ghosted edge overlay does.</summary>
    public void Render(GpuDevice gpu, float[] positions, Vector4[] cols, int segCount, GpuEdgeConst constants, float[]? pulls = null, bool ghostDepth = false)
    {
        if (segCount == 0 || positions.Length < 6) return;
        var ctx = gpu.Context;
        if (segBuf is null || segCount > segCap)
        {
            segCap = Math.Max(Round(segCount), segCap * 2);
            segBuf?.Dispose(); segView?.Dispose();
            segBuf = gpu.Structured(segCap * 2);
            segView = gpu.Device.CreateShaderResourceView(segBuf, null);
            boundSegs = null;
            boundPulls = null;
        }
        if (colBuf is null || segCount > colCap)
        {
            colCap = Math.Max(Round(segCount), colCap * 2);
            colBuf?.Dispose(); colView?.Dispose();
            colBuf = gpu.Structured(colCap);
            colView = gpu.Device.CreateShaderResourceView(colBuf, null);
        }
        // The segment ends are the model's own and never edited after import, so a reference match
        // means the buffer already holds them; the padded copy exists because three floats a record
        // do not split into structured-buffer records. The pull distances share the records and the
        // same rule, so the buffer is rebuilt when either changes or comes up short.
        if (!ReferenceEquals(boundSegs, positions) || !ReferenceEquals(boundPulls, pulls))
        {
            if (segScratch.Length < segCount * 2) segScratch = new Vector4[segCount * 2];
            for (var i = 0; i < segCount; i++)
            {
                var o = i * 6;
                var pl = pulls != null && i < pulls.Length ? pulls[i] : -1f;
                segScratch[i * 2] = new Vector4(positions[o], positions[o + 1], positions[o + 2], pl);
                segScratch[i * 2 + 1] = new Vector4(positions[o + 3], positions[o + 4], positions[o + 5], 0f);
            }
            gpu.Upload(segBuf, MemoryMarshal.AsBytes(segScratch.AsSpan(0, segCount * 2)));
            boundSegs = positions;
            boundPulls = pulls;
        }
        gpu.Upload(colBuf!, MemoryMarshal.AsBytes(cols.AsSpan(0, Math.Min(cols.Length, colCap))));
        var c = constants;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuEdgeConst, byte>(ref c), GpuEdgeConst.Size));

        ctx.OMSetRenderTargets(gpu.RenderTarget, ghostDepth ? gpu.GhostDepth : gpu.Depth);
        ctx.OMSetDepthStencilState(depthState, 0);
        ctx.OMSetBlendState(blend);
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
        // Both structured buffers are read in the vertex shader, so the pixel stage binds nothing.
        ctx.VSSetShaderResource(0, segView!);
        ctx.VSSetShaderResource(1, colView!);
        ctx.Draw((uint)(segCount * 6), 0);
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    public void Dispose()
    {
        segBuf?.Dispose();
        segView?.Dispose();
        colBuf?.Dispose();
        colView?.Dispose();
        consts.Dispose();
        ps.Dispose();
        vs.Dispose();
        raster.Dispose();
        depthState.Dispose();
        blend.Dispose();
        segBuf = null; segView = null; colBuf = null; colView = null;
        boundSegs = null;
        boundPulls = null;
    }
}
