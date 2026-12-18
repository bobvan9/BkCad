// The D3D11 shaded-mesh pass. The material is the software rasteriser's ShadeSurface, ported
// line for line so both backends agree per pixel: the same camera-fixed key and fill lights,
// the same (N·H)^24 sheen and (N·H)^120 glint lobes, the same grazing-angle contour and rim,
// the same section discard in world space, and the same sRGB encode on the way out because the
// target is an ordinary UNorm render target, not an sRGB one.
//
// The geometry arrives as the MeshData the kernel produced: positions double as world
// coordinates (BRep meshes carry no node transform), normals are per vertex, and each triangle
// is coloured by the face its first vertex belongs to, which is what the CPU loop reads too. The
// face id rides along per vertex as a nointerpolation input, which the hardware takes from one
// fixed vertex of the primitive; that is the same assumption the CPU makes when it reads F[i0], so
// both backends are wrong together if a triangle ever straddles two faces.
//
// Where the backends are known to differ: the hardware clips what crosses the near plane, while
// Renderer only discards w <= 1e-9 during the banded rebuild (Renderer.Parallel.cs BandMissTri
// returns false otherwise), so a triangle that crosses it is clipped here and blown up or skipped
// there. The camera keeps the near plane two scene radii in front of the model, so that needs the
// camera inside the body to matter. Depth itself is not a difference: the vertex shader maps the
// GL clip range onto the rasteriser's 0..1 (see VS_MAIN), and the rasteriser's polygon offset
// around DrawMesh has its D3D equivalent in the raster state below.

using BkCad.ThreeD.Kernel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BkCad.ThreeD.Render;

internal sealed unsafe class GpuMeshPass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            // The matrices as the four column groups BkCad stores them in, not as float4x4: the
            // default cbuffer packing for a matrix picks between M and M-transposed without saying
            // so, and an axis-aligned view hides the difference completely.
            float4 p0, p1, p2, p3;   // view-projection
            float4 v0, v1, v2, v3;   // view
            float4 uL1Ortho;   // key light direction, w: 1 orthographic
            float4 uL2Clip;    // fill light direction, w: 1 section active
            float4 uClip;      // section plane in world space
            float4 uK1;        // ambient, hemi, key, fill
            float4 uK2;        // contour, fresnel0, sheen, glint
            float4 uK3;        // tint sheen, rim
            float4 uK4;        // env: sun lobe, hot lobe, scale
            float4 uK5;        // env sky radiance
            float4 uK6;        // env ground radiance
        };

        // Renderer.Mul(m, w) for a matrix handed as its column groups, i.e. element (row, col) is
        // g[col][row]. The clip position comes back with w still in .w, which is what the fixed
        // function divide and the viewport depth map want.
        float4 MulColumns(float4 w, float4 g0, float4 g1, float4 g2, float4 g3)
        {
            return float4(
                dot(w, float4(g0.x, g1.x, g2.x, g3.x)),
                dot(w, float4(g0.y, g1.y, g2.y, g3.y)),
                dot(w, float4(g0.z, g1.z, g2.z, g3.z)),
                dot(w, float4(g0.w, g1.w, g2.w, g3.w)));
        }

        StructuredBuffer<float4> uFaces : register(t0);   // per face: base rgb, opacity; tint rgb, mix

        struct VIn
        {
            float3 p : POSITION;
            float3 n : NORMAL;
            uint f : FACEID;
        };

        // The varying names avoid WPOS, VPOS and VNORM: those are legacy system-value semantics, so
        // a pixel shader input carrying one reads the raster coordinates instead of the vertex.
        struct VOut
        {
            float4 pos : SV_Position;
            float3 wp : WORLDPOS;
            float3 vp : EYEPOS;
            float3 vn : VIEWNORMAL;
            nointerpolation uint f : FACEIDX;
        };

        VOut VS_MAIN(VIn i)
        {
            VOut o;
            float4 w = float4(i.p, 1.0);
            o.wp = i.p;
            o.vp = MulColumns(w, v0, v1, v2, v3).xyz;
            o.pos = MulColumns(w, p0, p1, p2, p3);
            // Vec.Perspective and Vec.Ortho are the GL forms, so z is -1..1, and Renderer.ToScreen
            // turns that into 0..1 on the way to its depth array. Doing the same here makes the
            // readback depth the rasteriser's numbers and moves D3D's 0 <= z <= w clip onto the
            // camera's visible range: left as GL z, D3D would clip everything nearer than the
            // mid-depth plane, which is what happens when the camera closes in on a large body.
            o.pos.z = 0.5 * (o.pos.z + o.pos.w);
            o.vn = MulColumns(float4(i.n, 0.0), v0, v1, v2, v3).xyz;
            o.f = i.f;
            return o;
        }

        // Srgb.Encode: linear light to the sRGB value the host paints.
        float Enc(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1.0 / 2.4) - 0.055;
        }

        // DrawMesh's two shaded passes: ghost = false draws the opaque faces (alpha 1), ghost = true
        // the ghost faces (0 < alpha < 1). A hidden face (alpha 0) and a face of the other pass are
        // discarded before shading or depth, which is how one face table feeds both draws.
        float4 Shade(VOut i, bool front, bool ghost)
        {
            if (uL2Clip.w > 0.5 && dot(i.wp, uClip.xyz) + uClip.w > 0) discard;

            float4 base0 = uFaces[i.f * 2];
            if (base0.a <= 0.0) discard;
            if (ghost ? base0.a >= 1.0 : base0.a < 1.0) discard;

            float nl = length(i.vn);
            float3 n = nl > 0 ? i.vn / nl : float3(0.0, 0.0, 0.0);
            if (!front) n = -n;

            float3 v;
            if (uL1Ortho.w > 0.5)
            {
                v = float3(0.0, 0.0, 1.0);
            }
            else
            {
                float3 pv = -i.vp;
                float pl = length(pv);
                v = pl > 0 ? pv / pl : float3(0.0, 0.0, 0.0);
            }

            float3 h = uL1Ortho.xyz + v;
            float hl = length(h);
            h = hl > 0 ? h / hl : float3(0.0, 0.0, 0.0);

            float d1 = max(dot(n, uL1Ortho.xyz), 0.0);
            float d2 = max(dot(n, uL2Clip.xyz), 0.0);
            float ndv = max(dot(n, v), 0.0);
            float u = 1.0 - ndv;
            float u2 = u * u;
            float u3 = u2 * u;
            float u5 = u2 * u3;
            float shade = (uK1.x + uK1.y * (0.5 + 0.5 * n.y) + uK1.z * d1 + uK1.w * d2) * (1.0 - uK2.x * u3);

            float nh = max(dot(n, h), 0.0);
            float s2 = nh * nh;
            float s4 = s2 * s2;
            float s8 = s4 * s4;
            float s16 = s8 * s8;
            float s32 = s16 * s16;
            float s64 = s32 * s32;
            float sheen = s16 * s8;
            float glint = s64 * s32 * s16 * s8;
            float spec = (uK2.y + (1.0 - uK2.y) * u5) * (uK2.z * sheen + uK2.w * glint) + uK3.y * u2;
            float gloss = shade + uK3.x * sheen;

            // Renderer.Material.ShadeSurface's environment reflection: mirror direction, sky by
            // elevation, key-light softbox lobes, all through the Schlick term.
            float3 r = 2.0 * ndv * n - v;
            float ek = saturate(r.y * 0.5 + 0.5);
            float sd = max(dot(r, uL1Ortho.xyz), 0.0);
            float sd2 = sd * sd;
            float sd4 = sd2 * sd2;
            float sd8 = sd4 * sd4;
            float sd16 = sd8 * sd8;
            float sd32 = sd16 * sd16;
            float sun = uK4.x * sd8 + uK4.y * sd32;
            float envK = uK4.z * (uK2.y + (1.0 - uK2.y) * u5);
            float3 env = envK * (lerp(uK6.rgb, uK5.rgb, ek) + sun);

            float4 tint = uFaces[i.f * 2 + 1];
            float3 c = base0.rgb * gloss + spec + env;
            c += (tint.rgb - c) * tint.w;
            return float4(Enc(c.r), Enc(c.g), Enc(c.b), ghost ? base0.a : 1.0);
        }

        float4 PS_OPAQUE(VOut i, bool front : SV_IsFrontFace) : SV_Target
        {
            return Shade(i, front, false);
        }

        float4 PS_GHOST(VOut i, bool front : SV_IsFrontFace) : SV_Target
        {
            return Shade(i, front, true);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11PixelShader psGhost;
    private readonly ID3D11InputLayout layout;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthState;
    private readonly ID3D11DepthStencilState depthGhostPre;
    private readonly ID3D11DepthStencilState depthGhost;
    private readonly ID3D11BlendState blendGhost;
    private readonly ID3D11BlendState blendKeep;
    private GpuVertex[] scratch = Array.Empty<GpuVertex>();
    private ID3D11Buffer? verts;
    private ID3D11Buffer? indices;
    private ID3D11Buffer? faceBuf;
    private ID3D11ShaderResourceView? facesView;
    private int vertCap;
    private int indexCap;
    private int faceCap;
    private MeshData? boundMesh;
    private float[]? boundPos;
    private uint[]? boundIdx;
    private int drawn;

    public GpuMeshPass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "meshpass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_OPAQUE", "meshpass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        var psGhostCode = Compiler.Compile(Hlsl, "PS_GHOST", "meshpass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        psGhost = device.CreatePixelShader(psGhostCode.Span);
        layout = device.CreateInputLayout(
            new[]
            {
                // Vortice orders these as (name, index, format, offset, slot, class, stepRate), i.e.
                // offset before slot, unlike the native D3D11_INPUT_ELEMENT_DESC. Named arguments so
                // the next person does not read the positions off the DXGI struct.
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float,
                    offset: 0, slot: 0, slotClass: InputClassification.PerVertexData, stepRate: 0),
                new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float,
                    offset: 12, slot: 0, slotClass: InputClassification.PerVertexData, stepRate: 0),
                new InputElementDescription("FACEID", 0, Format.R32_UInt,
                    offset: 24, slot: 0, slotClass: InputClassification.PerVertexData, stepRate: 0),
            },
            vsCode.Span);
        consts = device.CreateBuffer((uint)GpuFrame.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        // FrontCounterClockwise = true is what makes SV_IsFrontFace agree with RasterTri, which
        // calls a triangle front facing when its y-down screen-space area is negative. Measured:
        // with false the A/B frame shades the lit face as if its normal pointed away.
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            // Renderer.DrawSoftware wraps DrawMesh in EnablePolyOffset(FacePolyOffset) just to keep
            // an exact mesh's edges (which are not pulled) off the face plane despite float rounding;
            // the same value and no slope term here. A slope term reaches millimetres per pixel at a
            // grazing view and pushed a cover face back past the edges hidden behind it, and a flat
            // push much larger than the rounding needs does the same by a smaller margin.
            SlopeScaledDepthBias = 0f,
            DepthBias = (int)(Renderer.FacePolyOffset * (1 << 24)),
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
        // The ghost pass runs on the ghost depth, which starts as a copy of the opaque depth. The
        // prepass writes the nearest ghost surface in front of it (depth only), and the blended draw
        // keeps only that surface and writes no depth, so a pixel is blended once and a selected
        // face behind the ghost survives the pass.
        depthGhostPre = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunction.LessEqual,
            StencilEnable = false,
        });
        depthGhost = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.Zero,
            DepthFunc = ComparisonFunction.LessEqual,
            StencilEnable = false,
        });
        // Source alpha over destination colour; the alpha channel keeps the target's byte, which is
        // what the rasteriser's packed opaque pixels hold.
        blendGhost = device.CreateBlendState(
            new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.Zero, Blend.One));
        // Zero source over one destination leaves the target untouched while the prepass' pixel
        // shader still discards faces that do not belong to the ghost pass.
        blendKeep = device.CreateBlendState(
            new BlendDescription(Blend.Zero, Blend.One, Blend.Zero, Blend.One));
    }

    /// <summary>Draws one model's faces into the device's target, depth included: opaque faces first,
    /// then the ghost faces blended over them when the table carries any.</summary>
    public void Render(GpuDevice gpu, MeshData mesh, GpuFace[] faces, GpuFrame frameConstants, int faceCount = -1)
    {
        var ctx = gpu.Context;
        var vertexCount = mesh.Positions.Length / 3;
        var used = faceCount < 0 ? faces.Length : Math.Min(faceCount, faces.Length);
        if (vertexCount == 0 || mesh.Indices.Length < 3 || used == 0) return;
        EnsureBuffers(gpu, vertexCount, mesh.Indices.Length, used);

        // Only the frame constants and the face records change when the camera moves, so the vertex
        // arrays are rebuilt when the mesh or one of its arrays is a different object. A MeshData is
        // filled before it reaches the renderer and never edited afterwards.
        if (!ReferenceEquals(boundMesh, mesh) || !ReferenceEquals(boundPos, mesh.Positions) ||
            !ReferenceEquals(boundIdx, mesh.Indices))
        {
            UploadVerts(gpu, mesh, vertexCount);
            boundMesh = mesh; boundPos = mesh.Positions; boundIdx = mesh.Indices;
            drawn = mesh.Indices.Length - mesh.Indices.Length % 3;
        }
        var upload = Math.Min(used, faceCap / 2);
        gpu.Upload(faceBuf!, MemoryMarshal.AsBytes(faces.AsSpan(0, upload)));
        var ghosts = false;
        for (var i = 0; i < upload && !ghosts; i++)
        {
            var a = faces[i].Base.W;
            ghosts = a > 0f && a < 1f;
        }

        var f = frameConstants;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuFrame, byte>(ref f), GpuFrame.Size));

        ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.Depth);
        ctx.OMSetDepthStencilState(depthState, 0);
        // The edge pass runs with blending on and shares this device; the faces write it opaquely.
        ctx.OMSetBlendState(null);
        ctx.RSSetState(raster);
        ctx.RSSetViewport(new Vortice.Mathematics.Viewport
        {
            X = 0, Y = 0, Width = gpu.Width, Height = gpu.Height, MinDepth = 0, MaxDepth = 1,
        });
        ctx.IASetInputLayout(layout);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetVertexBuffers(0, new[] { verts! }, new uint[] { GpuVertex.Stride }, new uint[] { 0 });
        ctx.IASetIndexBuffer(indices!, Format.R32_UInt, 0);
        ctx.VSSetShader(vs, null, 0);
        ctx.PSSetShader(ps, null, 0);
        ctx.VSSetConstantBuffer(0, consts);
        ctx.PSSetConstantBuffer(0, consts);
        ctx.PSSetShaderResource(0, facesView!);
        ctx.DrawIndexed((uint)drawn, 0, 0);
        if (ghosts)
        {
            // Nearest ghost surface only, blended once per pixel: the prepass over the copied opaque
            // depth keeps the frontmost ghost in front of opaque geometry, and the second draw colors
            // only what that depth kept. Blending every ghost triangle accumulates (front and back of
            // each shell, parts nested behind each other) until the assembly is opaque again.
            gpu.CopyDepthToGhost();
            ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.GhostDepth);
            ctx.OMSetDepthStencilState(depthGhostPre, 0);
            ctx.OMSetBlendState(blendKeep);
            ctx.PSSetShader(psGhost, null, 0);
            ctx.DrawIndexed((uint)drawn, 0, 0);

            ctx.OMSetDepthStencilState(depthGhost, 0);
            ctx.OMSetBlendState(blendGhost);
            ctx.PSSetShader(psGhost, null, 0);
            ctx.DrawIndexed((uint)drawn, 0, 0);
        }
    }

    /// <summary>Face records for a uniform base colour and no selection tint: the shape the
    /// shaded style has before any face is hovered or picked, and what the A/B test compares on.</summary>
    public static GpuFace[] MakeFaces(MeshData mesh, Vector4 baseLinear)
    {
        var count = 1;
        foreach (var f in mesh.VertexFace) count = Math.Max(count, (int)(f + 0.5f) + 1);
        var faces = new GpuFace[count];
        var opaque = new Vector4(baseLinear.X, baseLinear.Y, baseLinear.Z, 1f);
        Array.Fill(faces, new GpuFace { Base = opaque, Tint = Vector4.Zero });
        return faces;
    }

    private void EnsureBuffers(GpuDevice gpu, int vertexCount, int indexCount, int faceCount)
    {
        var device = gpu.Device;
        if (verts is null || vertexCount > vertCap)
        {
            vertCap = Math.Max(Round(vertexCount), vertCap * 2);
            Dispose(ref verts);
            verts = Dynamic(device, BindFlags.VertexBuffer, vertCap * GpuVertex.Stride);
            boundMesh = null;
        }
        if (indices is null || indexCount > indexCap)
        {
            indexCap = Math.Max(Round(indexCount), indexCap * 2);
            Dispose(ref indices);
            indices = Dynamic(device, BindFlags.IndexBuffer, indexCap * 4);
            boundMesh = null;
        }
        if (faceBuf is null || faceCount * 2 > faceCap)
        {
            faceCap = Math.Max(Round(faceCount * 2), faceCap * 2);
            Dispose(ref faceBuf);
            facesView?.Dispose();
            faceBuf = gpu.Structured(faceCap);
            // D3D takes the stride and the element count from a structured buffer, so the view
            // needs no description.
            facesView = device.CreateShaderResourceView(faceBuf, null);
        }
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    private static void Dispose(ref ID3D11Buffer? buffer)
    {
        buffer?.Dispose();
        buffer = null;
    }

    private static ID3D11Buffer Dynamic(ID3D11Device device, BindFlags bind, int bytes) =>
        device.CreateBuffer((uint)bytes, bind, ResourceUsage.Dynamic, CpuAccessFlags.Write,
            ResourceOptionFlags.None, 0u);

    private void UploadVerts(GpuDevice gpu, MeshData mesh, int count)
    {
        var p = mesh.Positions;
        var normals = mesh.Normals;
        var vf = mesh.VertexFace;
        if (scratch.Length < count) scratch = new GpuVertex[count];
        for (var i = 0; i < count; i++)
        {
            var o = i * 3;
            var missing = o + 2 >= normals.Length;
            scratch[i] = new GpuVertex
            {
                X = p[o], Y = p[o + 1], Z = p[o + 2],
                Nx = missing ? 0f : normals[o],
                Ny = missing ? 0f : normals[o + 1],
                Nz = missing ? 1f : normals[o + 2],
                Face = i < vf.Length ? (uint)(vf[i] + 0.5f) : 0u,
            };
        }
        gpu.Upload(verts!, MemoryMarshal.AsBytes(scratch.AsSpan(0, count)));
        gpu.Upload(indices!, mesh.Indices.AsSpan(0, mesh.Indices.Length - mesh.Indices.Length % 3));
    }

    public void Dispose()
    {
        facesView?.Dispose();
        verts?.Dispose();
        indices?.Dispose();
        faceBuf?.Dispose();
        layout.Dispose();
        psGhost.Dispose();
        ps.Dispose();
        vs.Dispose();
        consts.Dispose();
        raster.Dispose();
        depthGhostPre.Dispose();
        depthGhost.Dispose();
        depthState.Dispose();
        blendGhost.Dispose();
        blendKeep.Dispose();
        facesView = null;
        verts = null;
        indices = null;
        faceBuf = null;
        boundMesh = null;
    }
}
