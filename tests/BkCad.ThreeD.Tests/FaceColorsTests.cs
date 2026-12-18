using BkCad.ThreeD.App;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class FaceColorsTests
{
    private static FaceInfo Face(string name, byte[]? color = null) => new() { Name = name, Color = color };

    private static AssemblyNode Leaf(string id) => new() { Id = id, Name = id, HasGeometry = true };

    private static AssemblyModel Assembly()
    {
        var sub = new AssemblyNode { Id = "0/2", Name = "Sub", IsAssembly = true };
        sub.Children.Add(Leaf("0/2/1"));
        sub.Children.Add(Leaf("0/2/2"));
        var root = new AssemblyNode { Id = "0", Name = "Root", IsAssembly = true };
        root.Children.Add(Leaf("0/1"));
        root.Children.Add(sub);
        root.Children.Add(Leaf("0/20"));
        return new AssemblyModel(root);
    }

    private static byte[] At(byte[] rgba, int face) => rgba.Skip(face * 4).Take(4).ToArray();

    [Fact]
    public void FileColorsShowUntilAppearanceOverridesThem()
    {
        var faces = new[]
        {
            Face("f1:0/1:f0", new byte[] { 255, 0, 0, 255 }),
            Face("f1:0/1:f1", new byte[] { 0, 0, 0, 0 }),
            Face("f1:0/1:f2"),
        };
        var doc = new PartDocument();
        var plain = FaceColors.Resolve(doc, Assembly(), faces);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(plain, 0));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, At(plain, 1));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, At(plain, 2));

        doc.Color = "#112233";
        doc.ColorOverride = true;
        var all = FaceColors.Resolve(doc, Assembly(), faces);
        for (var i = 0; i < faces.Length; i++)
            Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, At(all, i));
    }

    [Fact]
    public void ComponentColorsOverrideTheWholePartAndInheritToNestedComponents()
    {
        var faces = new[]
        {
            Face("f1:0/1:f0", new byte[] { 255, 0, 0, 255 }),
            Face("f1:0/2/1:f0"),
            Face("f1:0/2/2:f0"),
            Face("f1:0/2/2:f1"),
            Face("f1:0/20:f0"),
        };
        var doc = new PartDocument
        {
            Color = "#112233",
            ColorOverride = true,
            NodeColors = new() { ["0/2"] = "#0000ff", ["0/2/2"] = "#00ff00" },
        };
        var c = FaceColors.Resolve(doc, Assembly(), faces);
        // The whole-part override colours components without one of their own.
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, At(c, 0));
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, At(c, 4));
        // A sub-assembly colour reaches its leaves; the deeper component wins.
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(c, 1));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, At(c, 2));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, At(c, 3));
        // "0/2" must not match the sibling leaf whose id merely starts with it.
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, At(c, 4));

        doc.ColorOverride = false;
        var noWhole = FaceColors.Resolve(doc, Assembly(), faces);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(noWhole, 0));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, At(noWhole, 4));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(noWhole, 1));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, At(noWhole, 2));

        // Without an assembly there are no components, so only file colours and the whole-part
        // override apply.
        doc.NodeColors = null;
        doc.ColorOverride = true;
        var single = FaceColors.Resolve(doc, null, faces);
        for (var i = 0; i < faces.Length; i++)
            Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, At(single, i));
    }

    [Fact]
    public void EmptyFaceListNeedsNoColors()
    {
        Assert.Empty(FaceColors.Resolve(new PartDocument { ColorOverride = true }, Assembly(), Array.Empty<FaceInfo>()));
    }
}
