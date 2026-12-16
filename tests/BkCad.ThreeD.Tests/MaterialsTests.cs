using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class MaterialsTests
{
    [Fact]
    public void TheDefaultImportMaterialIsAluminum6061()
    {
        var material = Materials.DefaultImportMaterial();
        Assert.Equal("Aluminum 6061", material.Name);
        Assert.Equal(2700, material.Density);
        Assert.True(Materials.ValidElastic(material));
        Assert.NotSame(material, Materials.DefaultImportMaterial());
    }
}
