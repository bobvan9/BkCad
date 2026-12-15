// Ported from reference/everything/src/parametric/src/kernel/protocol.ts (AGPL-3.0-only)
// (worker request/response envelopes) and the AsmRequest union of kernel/assembly.ts.
// Messages exchanged between the parametric UI and the geometry kernel.

namespace BkCad.Parametric.Kernel;

/// <summary>Assembly requests: building parts, placing components, interference, mass (see AssemblyBuilder).</summary>
public sealed class AsmRequest
{
    public string Op { get; set; } = ""; // build | scene | drop | interference | mass | project
    public List<AsmPartBuild>? Parts { get; set; }
    public List<AsmSceneItem>? Items { get; set; }
    public List<string>? Keep { get; set; }
    /// <summary>A group per scene item; pairs in one group are not checked.</summary>
    public List<int>? Groups { get; set; }
    /// <summary>False leaves out the meshes of the shared solids.</summary>
    public bool? Mesh { get; set; }
    /// <summary>kg/m³ for each scene item.</summary>
    public List<double>? Densities { get; set; }
    public List<ProjectionRequest>? Views { get; set; }

    public AsmRequest Clone() => new()
    {
        Op = Op,
        Parts = Parts?.Select(p => new AsmPartBuild
        {
            Key = p.Key,
            Features = p.Features,
            Blobs = new Dictionary<string, string>(p.Blobs),
            Quality = p.Quality,
            Invalid = p.Invalid == null ? null : new Dictionary<string, string>(p.Invalid),
        }).ToList(),
        Items = Items?.Select(i => new AsmSceneItem { Part = i.Part, M = (double[])i.M.Clone(), Name = i.Name, Color = i.Color, Hidden = i.Hidden }).ToList(),
        Keep = Keep?.ToList(),
        Groups = Groups?.ToList(),
        Mesh = Mesh,
        Densities = Densities?.ToList(),
        Views = Views,
    };
}

public sealed class KernelWorkerRequest
{
    public int Id { get; set; }
    /// <summary>init | reset | build | mass | flatPattern | weldVolumes | project | measure | export | checkImport | feaSurface | convertSolidWorks | convertIges | asm | debugFail</summary>
    public string Type { get; set; } = "";
    /// <summary>build: req.blobs holds only file data the worker does not have yet.</summary>
    public BuildRequest? Req { get; set; }
    /// <summary>build: every blob id still in use (the worker drops the rest).</summary>
    public List<string>? Blobs { get; set; }
    public List<ProjectionRequest>? Views { get; set; }
    public MeasureTarget? A { get; set; }
    public MeasureTarget? B { get; set; }
    public string? Format { get; set; }
    public int Quality { get; set; }
    public string? Name { get; set; }
    public string? Text { get; set; }
    public double Tolerance { get; set; }
    public byte[]? Data { get; set; }
    public AsmRequest? Asm { get; set; }
    public string? Mode { get; set; }

    /// <summary>A deep copy, as postMessage's structured clone would hand the worker.</summary>
    public KernelWorkerRequest Clone() => new()
    {
        Id = Id,
        Type = Type,
        Req = Req == null ? null : new BuildRequest
        {
            Features = Req.Features,
            UpTo = Req.UpTo,
            Blobs = new Dictionary<string, string>(Req.Blobs),
            Quality = Req.Quality,
            Invalid = Req.Invalid == null ? null : new Dictionary<string, string>(Req.Invalid),
            Preview = Req.Preview,
        },
        Blobs = Blobs?.ToList(),
        Views = Views,
        A = A,
        B = B,
        Format = Format,
        Quality = Quality,
        Name = Name,
        Text = Text,
        Tolerance = Tolerance,
        Data = Data == null ? null : (byte[])Data.Clone(),
        Asm = Asm?.Clone(),
        Mode = Mode,
    };
}

public sealed class KernelWorkerResponse
{
    public int Id { get; set; }
    public bool Ok { get; set; }
    public object? Result { get; set; }
    /// <summary>Bytes of WebAssembly memory after the request (assembly requests; builds report it in their result).</summary>
    public long? Heap { get; set; }
    /// <summary>Fatal: the OpenCascade module aborted and the worker must be replaced.</summary>
    public string? Error { get; set; }
    public bool? Fatal { get; set; }
}
