// Ported from reference/everything/src/parametric/src/formats/sldprt/index.ts (AGPL-3.0-only).
// Reads SolidWorks part files (.sldprt): finds the Parasolid solid stored in
// the file and converts it to STEP for the regular import path. The feature
// history is not read; the part arrives as an imported body.

using System.Text.RegularExpressions;
using BkCad.Core;

namespace BkCad.ThreeD.Formats.Sldprt;

public sealed class SolidWorksImport
{
    public string Step { get; set; } = "";
    public int Solids { get; set; }
    public int Sheets { get; set; }
    public int Faces { get; set; }
    public int Approximated { get; set; }
    public int Skipped { get; set; }
    public List<string> Problems { get; set; } = new();
}

public static class Sldprt
{
    private const string OLD_VERSION = "This part was saved by a SolidWorks version older than 2003, which 3D cannot read. Open it in a newer SolidWorks and save it again, or export it as STEP.";

    public static SolidWorksImport SolidWorksToStep(byte[] data, string name)
    {
        if (Regex.IsMatch(name, "[.]sldasm$", RegexOptions.IgnoreCase))
            throw new SolidWorksError("SolidWorks assemblies cannot be opened yet. Open each part (.sldprt) on its own, or export the assembly as STEP.");
        if (Regex.IsMatch(name, "[.]slddrw$", RegexOptions.IgnoreCase))
            throw new SolidWorksError("SolidWorks drawings cannot be opened. Open the part (.sldprt) instead.");
        var (kind, streams) = Container.ReadStreams(data);
        var transmits = Container.FindTransmits(streams);
        if (transmits.Count == 0)
        {
            // Files from before about 2003 store their solid in a format this reader does not know.
            if (kind == "ole2") throw new SolidWorksError(OLD_VERSION);
            throw new SolidWorksError("No solid geometry was found in this SolidWorks file.");
        }
        // Each configuration keeps its own bodies: the saved result in
        // Config-N-Partition, or, in newer files, in Config-N-FeatureBodies/LocalBodies
        // (one transmit per body). Take the lowest-numbered configuration with faces.
        var cands = new List<(int Config, bool Partition, XtTransmit X)>();
        Exception? unreadable = null;
        foreach (var t in transmits)
        {
            if (t.Kind == "deltas" || Regex.IsMatch(t.Stream, "GhostPartition|ResolvedFeatures")) continue;
            var m = Regex.Match(t.Stream, "Config-([0-9]+)-");
            XtTransmit x;
            try { x = Xt.ParseTransmit(t.Data); }
            catch (Exception e)
            {
                Diagnostics.Report($"SLDPRT: configuration transmit '{t.Stream}' could not be parsed", e);
                unreadable = e;
                continue;
            }
            var faces = 0;
            foreach (var n in x.Nodes.Values) if (n.Name == "FACE") faces++;
            if (faces > 0) cands.Add((m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0, Regex.IsMatch(t.Stream, "Partition$"), x));
        }
        if (cands.Count == 0)
        {
            if (unreadable is XtError && unreadable.Message.Contains("schema")) throw new SolidWorksError(OLD_VERSION);
            throw new SolidWorksError("No solid geometry was found in this SolidWorks file.");
        }
        var config = cands.Min(c => c.Config);
        var chosen = cands.Where(c => c.Config == config).ToList();
        if (chosen.Any(c => c.Partition)) chosen = chosen.Where(c => c.Partition).ToList();
        List<XtNode> Bodies(XtTransmit x) => x.Nodes.Values.Where(n => n.Name == "BODY").ToList();
        var parts = chosen.Select(c => new StepPart { Graph = new Graph(c.X.Nodes), Bodies = Bodies(c.X) }).ToList();
        var r = SldprtStep.WriteStep(parts, Regex.Replace(name, "[.][^.]+$", ""));
        if (r.Faces == 0) throw new SolidWorksError("The solid in this SolidWorks file could not be converted.");
        return new SolidWorksImport
        {
            Step = r.Text,
            Solids = r.Solids,
            Sheets = r.Sheets,
            Faces = r.Faces,
            Approximated = r.Approximated,
            Skipped = r.Skipped,
            Problems = r.Problems,
        };
    }
}
