using System.Text;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class PmiTests
{
    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "step", name);

    private static readonly string[] Markers =
    {
        "ANNOTATION_TEXT_OCCURRENCE",
        "ANNOTATION_CURVE_OCCURRENCE",
        "TESSELLATED_ANNOTATION_OCCURRENCE",
        "ANNOTATION_SYMBOL_OCCURRENCE",
        "ANNOTATION_FILL_AREA_OCCURRENCE",
    };

    [Theory]
    [MemberData(nameof(MarkerData))]
    public void MarkerDetectionAcceptsEveryGraphicalAnnotationEntityCaseInsensitively(string marker)
    {
        Assert.True(StepPmi.MayContainPmi("DATA;\n#1=" + marker.ToLowerInvariant() + "('',(),#2);"));
        Assert.False(StepPmi.MayContainPmi("DATA;\n#1=CARTESIAN_POINT('',(0.,0.,0.));"));
        Assert.False(StepPmi.MayContainPmi(null));
        Assert.False(StepPmi.MayContainPmi("  \r\n"));
    }

    public static IEnumerable<object[]> MarkerData() => Markers.Select(m => new object[] { m });

    [Fact]
    public void FileMarkerDetectionFindsEntityAcrossChunkBoundaryAndHonorsCancellation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bk3d_pmi_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var marker in Markers)
            {
                const int start = 64 * 1024 - 10;
                var bytes = Encoding.ASCII.GetBytes(marker.ToLowerInvariant());
                var data = new byte[start + bytes.Length + 4];
                Array.Fill(data, (byte)' ');
                Array.Copy(bytes, 0, data, start, bytes.Length);
                var path = Path.Combine(dir, marker + ".stp");
                File.WriteAllBytes(path, data);
                Assert.True(StepPmi.MayContainPmiFile(path));
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => StepPmi.MayContainPmiFile(path, cts.Token));
            }
            var plain = new byte[64 * 1024 + 100];
            Array.Fill(plain, (byte)'x');
            var plainPath = Path.Combine(dir, "plain.stp");
            File.WriteAllBytes(plainPath, plain);
            Assert.False(StepPmi.MayContainPmiFile(plainPath));
            Assert.True(StepPmi.MayContainPmiFile(FixturePath("pmi-text.stp")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ReadsGraphicalAnnotationCurvesAndFillsFromAp242File()
    {
        var path = FixturePath("pmi-graphical.stp");
        var pmi = StepPmi.Read(null, path);
        Assert.False(pmi.IsEmpty);
        Assert.NotEmpty(pmi.Lines);
        Assert.NotEmpty(pmi.Tris);
        Assert.Equal(0, pmi.Lines.Length % 6);
        Assert.Equal(0, pmi.Tris.Length % 9);
        Assert.All(pmi.Lines, v => Assert.True(float.IsFinite(v)));
        Assert.All(pmi.Tris, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void ReadsDirectCompositeAndMappedTextAnnotations()
    {
        var step = File.ReadAllText(FixturePath("pmi-text.stp"));
        Assert.True(StepPmi.MayContainPmi(step));
        var pmi = StepPmi.Read(step);
        Assert.Empty(pmi.Lines);
        Assert.Empty(pmi.Tris);
        Assert.Equal(5, pmi.Texts.Count);
        var byText = pmi.Texts.ToDictionary(t => t.Text, StringComparer.Ordinal);

        AssertText(byText["DIRECT"], new Vec3(12, 34, 56), new Vec3(0, 1, 0), new Vec3(-1, 0, 0), "center");
        AssertText(byText["LEFT"], new Vec3(1, 2, 3), new Vec3(1, 0, 0), new Vec3(0, 1, 0), "left");
        AssertText(byText["RIGHT"], new Vec3(4, 5, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), "right");
        AssertText(byText["MAP-A"], new Vec3(7, 23, 27), new Vec3(0, 1, 0), new Vec3(-1, 0, 0), "center");
        AssertText(byText["MAP-B"], new Vec3(12, 19, 29), new Vec3(0, 1, 0), new Vec3(-1, 0, 0), "right");
    }

    [Fact]
    public void AssemblyReadIncludesPmiOnlyWhenRequested()
    {
        var step = File.ReadAllText(FixturePath("pmi-text.stp"));
        var without = AssemblyModel.Read(step);
        Assert.NotNull(without);
        Assert.Null(without!.Pmi);
        var with = AssemblyModel.Read(step, withPmi: true);
        Assert.NotNull(with);
        Assert.NotNull(with!.Pmi);
        Assert.Equal(5, with.Pmi!.Texts.Count);
    }

    [Fact]
    public void TransformedAppliesRotationScaleAndOffsetToGeometryAndText()
    {
        var source = new PmiModel
        {
            Lines = new float[] { 1, 0, 0, 0, 2, 0 },
            Tris = new float[] { 0, 0, 1, 1, 0, 0, 0, 1, 0 },
            Texts = new[]
            {
                new PmiText
                {
                    Text = "label", Position = new Vec3(1, 2, 3),
                    X = new Vec3(1, 0, 0), Y = new Vec3(0, 1, 0), Align = "right",
                },
            },
        };
        var rotation = PartTransform.RotationAboutZ(90);
        var moved = source.Transformed(rotation, new Vec3(10, 20, 30), 2);

        Assert.Equal(new float[] { 10, 22, 30, 6, 20, 30 }, moved.Lines);
        Assert.Equal(new float[] { 10, 20, 32, 10, 22, 30, 8, 20, 30 }, moved.Tris);
        var text = Assert.Single(moved.Texts);
        Assert.Equal("label", text.Text);
        Assert.Equal("right", text.Align);
        CloseVec(new Vec3(6, 22, 36), text.Position);
        CloseVec(new Vec3(0, 1, 0), text.X);
        CloseVec(new Vec3(-1, 0, 0), text.Y);
        Assert.Same(source, source.Transformed(Quat.Identity, Vec3.Zero, 1));
        Assert.Same(PmiModel.Empty, PmiModel.Empty.Transformed(rotation, new Vec3(10, 20, 30), 2));
    }

    private static void AssertText(PmiText text, Vec3 position, Vec3 x, Vec3 y, string align)
    {
        CloseVec(position, text.Position);
        CloseVec(x, text.X);
        CloseVec(y, text.Y);
        Assert.Equal(align, text.Align);
    }

    private static void CloseVec(Vec3 expected, Vec3 actual)
    {
        H.CloseTo(expected.X, actual.X, 6);
        H.CloseTo(expected.Y, actual.Y, 6);
        H.CloseTo(expected.Z, actual.Z, 6);
    }
}
