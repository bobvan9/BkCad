using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BkCad.ThreeD.Formats.Sldprt;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;

namespace BkCad.ThreeD.Tests;

public class XtTextTests
{
    private static string Header(string schema, int? maxType = null, int userFields = 0, string modeller = ": TRANSMIT FILE created by modeller version 3000000")
    {
        var sb = new StringBuilder();
        sb.Append('T');
        sb.Append(modeller.Length).Append(' ').Append(modeller);
        sb.Append(schema.Length).Append(' ').Append(schema);
        if (maxType is int max) sb.Append(max).Append(' ');
        sb.Append(userFields).Append(' ');
        return sb.ToString();
    }

    private static string Str(string s) => $"{s.Length} {s}";

    private static string Field(string name, int ptrClass, int count, string? code = null, bool? transmitted = null)
    {
        var sb = new StringBuilder();
        sb.Append(Str(name)).Append(ptrClass).Append(' ').Append(count).Append(' ');
        if (ptrClass == 0) sb.Append(Str(code ?? throw new ArgumentNullException(nameof(code))));
        if (count == 1) sb.Append(transmitted == false ? "F" : "T");
        return sb.ToString();
    }

    private static XtTransmit Parse(string text) => XtText.ParseTransmit(Encoding.ASCII.GetBytes(text));

    [Fact]
    public void ParsesNodesOfTheBaseSchemaWhenTheKeyHasNoBase()
    {
        // Line breaks may fall inside a token; the trailing space of the last line is optional.
        var x = Parse(Header("SCH_3000000_13006") + "2 3 1 ab\nc1 0 ");
        Assert.Equal("SCH_3000000_13006", x.Schema);
        Assert.Single(x.Nodes);
        var n = x.Nodes[1];
        Assert.Equal("WORKSPACE", n.Name);
        Assert.Equal(1, n.Id);
        Assert.Equal("abc", n.F["ws"]);
    }

    [Fact]
    public void SkipsTheCommonTextHeader()
    {
        var payload = Header("SCH_3000000_13006") + "2 3 1 abc1 0 ";
        var preamble = "**PART1;FORMAT=text;\r\n**PART2;\r\n**END_OF_HEADER***********\r\n";
        var x = Parse(preamble + payload);
        Assert.Equal("abc", x.Nodes[1].F["ws"]);
        // A header terminated by a bare LF works too.
        var lf = Parse("**END_OF_HEADER**\n" + payload);
        Assert.Equal("abc", lf.Nodes[1].F["ws"]);
    }

    [Fact]
    public void ReadsAnUnchangedEmbeddedSchemaMarker()
    {
        var x = Parse(Header("SCH_3000000_30000_13006", maxType: 205) + "82 255 3 1 2 3 4 1 0 ");
        Assert.Equal("INT_VALUES", x.Nodes[1].Name);
        Assert.Equal(new object?[] { 2.0, 3.0, 4.0 }, Assert.IsType<object?[]>(x.Nodes[1].F["values"]));
    }

    [Fact]
    public void ReadsADeltaThatAppendsAVariableField()
    {
        // INT_VALUES has one field (values, variable). Delete it, append extra (u, variable).
        var delta = "DA" + Field("extra", 0, 1, "u", true) + "Z";
        var x = Parse(Header("SCH_3000000_30000_13006", maxType: 205) + "82 1 " + delta + "2 1 10 100 1 0 ");
        var n = x.Nodes[1];
        Assert.Equal("INT_VALUES", n.Name);
        Assert.Equal(new object?[] { 10.0, 100.0 }, Assert.IsType<object?[]>(n.F["extra"]));
        Assert.False(n.F.ContainsKey("values"));
    }

    [Fact]
    public void ReadsADeltaThatInsertsBeforeACopiedField()
    {
        // Insert flag (short) before the copied variable values field.
        var delta = "I" + Field("flag", 0, 0, "n") + "CZ";
        var x = Parse(Header("SCH_3000000_30000_13006", maxType: 205) + "82 2 " + delta + "2 1 -7 5 6 1 0 ");
        var n = x.Nodes[1];
        Assert.Equal(-7.0, Assert.IsType<double>(n.F["flag"]));
        Assert.Equal(new object?[] { 5.0, 6.0 }, Assert.IsType<object?[]>(n.F["values"]));
    }

    [Fact]
    public void ReadsAFullEmbeddedDefinitionWithUserFields()
    {
        var schema = Str("TESTTYPE") + Str("Test type") + Field("count", 0, 0, "d") + Field("items", 0, 1, "f", true);
        var text = Header("SCH_3000000_30000_13006", maxType: 255, userFields: 2)
            + "204 2 " + schema + "2 7 -4 1.5 2.5 ?9 1 0 ";
        var x = Parse(text);
        var n = x.Nodes[7];
        Assert.Equal("TESTTYPE", n.Name);
        Assert.Equal(204, n.Type);
        Assert.Equal(-4.0, Assert.IsType<double>(n.F["count"]));
        Assert.Equal(new object?[] { 1.5, 2.5 }, Assert.IsType<object?[]>(n.F["items"]));
    }

    [Fact]
    public void DecodesEveryFieldCodec()
    {
        var fields = new (string Name, string Spec)[]
        {
            ("byte", Field("byte", 0, 0, "u")),
            ("character", Field("character", 0, 0, "c")),
            ("logical", Field("logical", 0, 0, "l")),
            ("nnull", Field("nnull", 0, 0, "n")),
            ("short", Field("short", 0, 0, "n")),
            ("unicode", Field("unicode", 0, 0, "w")),
            ("intnull", Field("intnull", 0, 0, "d")),
            ("ptr", Field("ptr", 12, 0)),
            ("ptr2", Field("ptr2", 12, 0)),
            ("tagnull", Field("tagnull", 0, 0, "t")),
            ("tag", Field("tag", 0, 0, "t")),
            ("dbl", Field("dbl", 0, 0, "f")),
            ("vecnull", Field("vecnull", 0, 0, "v")),
            ("vec", Field("vec", 0, 0, "v")),
            ("box", Field("box", 0, 0, "b")),
            ("inter", Field("inter", 0, 0, "i")),
        };
        var values = "255 \\0T?-12 9731 ?0 12 ?42 -1.25e+2 ?1 2 3 0 1 2 3 4 5 ?";
        var schema = Str("CODECS") + Str("Test") + string.Concat(fields.Select(f => f.Spec));
        var text = Header("SCH_3000000_30000_13006", maxType: 205)
            + "205 " + fields.Length + " " + schema + "1 " + values + "1 0 ";
        var f = Parse(text).Nodes[1].F;
        Assert.Equal(255.0, Assert.IsType<double>(f["byte"]));
        Assert.Equal("\0", Assert.IsType<string>(f["character"]));
        Assert.True(Assert.IsType<bool>(f["logical"]));
        Assert.Null(f["nnull"]);
        Assert.Equal(-12.0, Assert.IsType<double>(f["short"]));
        Assert.Equal(new string((char)9731, 1), Assert.IsType<string>(f["unicode"]));
        Assert.Null(f["intnull"]);
        Assert.Null(f["ptr"]);
        Assert.Equal(12.0, Assert.IsType<double>(f["ptr2"]));
        Assert.Null(f["tagnull"]);
        Assert.Equal(42.0, Assert.IsType<double>(f["tag"]));
        Assert.Equal(-125.0, Assert.IsType<double>(f["dbl"]));
        Assert.All(Assert.IsType<double[]>(f["vecnull"]), v => Assert.True(double.IsNaN(v)));
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(f["vec"]));
        Assert.Equal(new double[] { 0, 1, 2, 3, 4, 5 }, Assert.IsType<double[]>(f["box"]));
        Assert.All(Assert.IsType<double[]>(f["inter"]), v => Assert.True(double.IsNaN(v)));
    }

    [Fact]
    public void RejectsMarksInsideACompositeValue()
    {
        var schema = Str("HALF") + Str("") + Field("pos", 0, 0, "v");
        var text = Header("SCH_3000000_30000_13006", maxType: 205) + "205 1 " + schema + "1 1 ? 3 1 0 ";
        Assert.Throws<XtError>(() => Parse(text));
    }

    [Fact]
    public void RejectsOpaquePointersWhenValuesAreRead()
    {
        var schema = Str("OPAQUE") + Str("") + Field("values", 0, 0, "q");
        var text = Header("SCH_3000000_30000_13006", maxType: 205) + "205 1 " + schema + "1 1 1 0 ";
        var ex = Assert.Throws<XtError>(() => Parse(text));
        Assert.Contains("opaque", ex.Message);
    }

    [Fact]
    public void DecodesCharacterEscapesAndSpaceRuns()
    {
        // A fixed 13-character field: \0 \n \r \\ take four, \9 the other nine spaces.
        var schema = Str("CHARS") + Str("") + Field("text", 0, 13, "c");
        var text = Header("SCH_3000000_30000_13006", maxType: 205) + "205 1 " + schema + "1 \\0\\n\\r\\\\\\9" + "1 0 ";
        var x = Parse(text);
        Assert.Equal("\0\r\n\\         ", Assert.IsType<string>(x.Nodes[1].F["text"]));
    }

    [Fact]
    public void LeavesBackslashesAloneInSchemasBefore12000()
    {
        var schema = Str("OLD") + Str("") + Field("text", 0, 0, "c");
        var text = Header("SCH_11000_11000_13006", maxType: 205) + "205 1 " + schema + "1 \\1 0 ";
        // With escapes off the backslash is the value itself; escapes on would fail
        // because '1' is not an escape letter.
        var x = Parse(text);
        Assert.Equal("\\", Assert.IsType<string>(x.Nodes[1].F["text"]));
    }

    [Fact]
    public void SkipsACountBeforeTheFirstNodeOfANewerTextStream()
    {
        var newest = ": TRANSMIT FILE created by modeller version 3401241";
        // No base schema key: a leading count followed by node type 29 and index 1.
        var x = Parse(Header("SCH_3300000_13006", modeller: newest) + "5 29 1 0 0 0 0 0 1 2 3 1 0 ");
        Assert.Single(x.Nodes);
        Assert.Equal("POINT", x.Nodes[1].Name);
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(x.Nodes[1].F["pvec"]));
        // A stream that does not start that way is read as before.
        var plain = Parse(Header("SCH_3300000_13006", modeller: newest) + "29 1 0 0 0 0 0 1 2 3 1 0 ");
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(plain.Nodes[1].F["pvec"]));
        // Older writers never place a count there.
        var older = Parse(Header("SCH_3300000_13006", modeller: ": TRANSMIT FILE created by modeller version 3300000") + "29 1 0 0 0 0 0 1 2 3 1 0 ");
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(older.Nodes[1].F["pvec"]));
    }

    [Fact]
    public void ParsesNodesOfTheV30BaseSchema()
    {
        var text = Header("SCH_3000000_30000")
            + "29 2 7 0 0 0 0 1 2 3 "
            + "52 3 9 0 0 0 0 0 +1 2 3 0 1 0 0.5 0.6 0.8 1 0 0 "
            + "40 2 4 1 0.5 3 0.01 0.02 0.03 0.04 0.1 0.2 0.3 0.4 0.5 0.6 "
            + "1 0 ";
        var x = Parse(text);
        var point = x.Nodes[2];
        Assert.Equal("POINT", point.Name);
        Assert.Equal(7.0, point.F["node_id"]);
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(point.F["pvec"]));
        var cone = x.Nodes[3];
        Assert.Equal("CONE", cone.Name);
        Assert.Equal("+", cone.F["sense"]);
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(cone.F["pvec"]));
        Assert.Equal(new double[] { 0, 1, 0 }, Assert.IsType<double[]>(cone.F["axis"]));
        Assert.Equal(0.5, cone.F["radius"]);
        Assert.Equal(0.6, cone.F["sin_half_angle"]);
        Assert.Equal(0.8, cone.F["cos_half_angle"]);
        Assert.Equal(new double[] { 1, 0, 0 }, Assert.IsType<double[]>(cone.F["x_axis"]));
        var chart = x.Nodes[4];
        Assert.Equal("CHART", chart.Name);
        Assert.Equal(new object?[] { 0.03, 0.04 }, Assert.IsType<object?[]>(chart.F["parameter_error"]));
        var hvec = Assert.IsType<object?[]>(chart.F["hvec"]);
        Assert.Equal(2, hvec.Length);
        Assert.Equal(new double[] { 0.1, 0.2, 0.3 }, Assert.IsType<double[]>(hvec[0]));
        Assert.Equal(new double[] { 0.4, 0.5, 0.6 }, Assert.IsType<double[]>(hvec[1]));
    }

    [Fact]
    public void ParsesNodesOfAnOlderStandardKeyWithEditedLayouts()
    {
        // Schema 8008: BODY without geometry_state, HALFEDGE without its
        // attribute pointer, CURVE_DATA without its analytic form, LIST without
        // the transmission flag and ATTRIB_DEF with thirteen legal owners.
        var text = Header("SCH_800000_8008", modeller: ": TRANSMIT FILE created by modeller version 2400216")
            + "12 1 3150 0 0 0 0 0 3 1e3 1e-8 0 0 0 2 0 1 5 6 7 8 9 10 11 "
            + "70 2 0 1 0 0 4 3 20 8 12 12 1 "
            + "17 5 1 2 3 4 5 6 7 8 +135 15 0 "
            + "80 1 239 959 960 9000 1 1 1 1 1 1 1 1 FFFFTFTFFFFFF1 1 0 ";
        var x = Parse(text);
        var body = x.Nodes[1];
        Assert.Equal("BODY", body.Name);
        Assert.Equal(22, body.F.Count);
        Assert.Equal(3150.0, body.F["highest_node_id"]);
        Assert.Equal(1.0, body.F["body_type"]);
        Assert.Equal(5.0, body.F["shell"]);
        Assert.Equal(11.0, body.F["vertex"]);
        Assert.False(body.F.ContainsKey("nom_geom_state"));
        var list = x.Nodes[2];
        Assert.Equal("LIST", list.Name);
        Assert.Equal(11, list.F.Count);
        Assert.Equal(4.0, list.F["list_type"]);
        Assert.Equal(8.0, list.F["size_of_entry"]);
        Assert.Equal(1.0, list.F["finger_index"]);
        Assert.False(list.F.ContainsKey("notransmit"));
        var halfedge = x.Nodes[5];
        Assert.Equal("HALFEDGE", halfedge.Name);
        Assert.Equal(9, halfedge.F.Count);
        Assert.Equal(1.0, halfedge.F["loop"]);
        Assert.Equal(6.0, halfedge.F["edge"]);
        Assert.Equal("+", halfedge.F["sense"]);
        Assert.False(halfedge.F.ContainsKey("attributes_features"));
        var data = x.Nodes[15];
        Assert.Equal("CURVE_DATA", data.Name);
        Assert.Equal(1, data.F.Count);
        Assert.Equal(0.0, data.F["self_int"]);
        Assert.False(data.F.ContainsKey("analytic_form"));
        var def = x.Nodes[239];
        Assert.Equal("ATTRIB_DEF", def.Name);
        Assert.Equal(6, def.F.Count);
        Assert.Equal(959.0, def.F["next"]);
        Assert.Equal(960.0, def.F["identifier"]);
        Assert.Equal(9000.0, def.F["type_id"]);
        Assert.Equal(8, Assert.IsType<object?[]>(def.F["actions"]).Length);
        var owners = Assert.IsType<object?[]>(def.F["allowed_owners"]);
        Assert.Equal(13, owners.Length);
        Assert.False(Assert.IsType<bool>(owners[3]));
        Assert.True(Assert.IsType<bool>(owners[4]));
        Assert.False(Assert.IsType<bool>(owners[5]));
        Assert.True(Assert.IsType<bool>(owners[6]));
        Assert.Equal(new object?[] { 1.0 }, Assert.IsType<object?[]>(def.F["fields"]));
        Assert.False(def.F.ContainsKey("legal_owners"));
        Assert.False(def.F.ContainsKey("field_names"));
    }

    [Fact]
    public void ParsesStandardKey31001WithMeshFieldsAndListEdits()
    {
        var text = Header("SCH_3100000_31001", modeller: ": TRANSMIT FILE created by modeller version 3100000")
            + "12 1 10 0 0 0 0 0 0 0 0 1e3 1e-8 0 0 0 1 0 1 1 4 5 6 7 0 0 8 9 10 0 0 0 0 0 0 11 "
            + "70 2 0 4 T1 0 0 3 20 2 12 12 "
            + "19 8 1 0 1 0 0 5 S14 "
            + "74 2 12 2 0 0 13 14 "
            + "1 0 ";
        var x = Parse(text);
        var body = x.Nodes[1];
        Assert.Equal("BODY", body.Name);
        Assert.Equal(34, body.F.Count);
        Assert.Equal(10.0, body.F["highest_node_id"]);
        Assert.Null(body.F["construction_mesh"]);
        Assert.Null(body.F["container_ref"]);
        Assert.Equal(1.0, body.F["nom_geom_state"]);
        Assert.Equal(4.0, body.F["shell"]);
        Assert.Equal(8.0, body.F["region"]);
        Assert.Equal(0.0, body.F["index_origin"]);
        Assert.Equal(0.0, body.F["min_local_id"]);
        Assert.Equal(11.0, body.F["mesh_offset_ref"]);
        Assert.False(body.F.ContainsKey("owner"));
        var list = x.Nodes[2];
        Assert.Equal("LIST", list.Name);
        Assert.Equal(11, list.F.Count);
        Assert.Equal(4.0, list.F["entry_kind"]);
        Assert.True(Assert.IsType<bool>(list.F["transmission_flag"]));
        Assert.Equal(1.0, list.F["owner"]);
        Assert.Equal(3.0, list.F["list_length"]);
        Assert.Equal(20.0, list.F["block_length"]);
        Assert.Equal(2.0, list.F["cursor_index"]);
        Assert.Equal(12.0, list.F["cursor_block"]);
        Assert.Equal(12.0, list.F["list_block"]);
        Assert.False(list.F.ContainsKey("finger_index"));
        var region = x.Nodes[8];
        Assert.Equal("REGION", region.Name);
        Assert.Equal(8, region.F.Count);
        Assert.Equal("S", region.F["type"]);
        Assert.Equal(14.0, region.F["owner_ref"]);
        var block = x.Nodes[12];
        Assert.Equal("POINTER_LIS_BLOCK", block.Name);
        Assert.Equal(4, block.F.Count);
        Assert.Equal(2.0, block.F["n_entries"]);
        Assert.Equal(0.0, block.F["index_origin"]);
        Assert.Null(block.F["next_block"]);
        Assert.Equal(new object?[] { 13.0, 14.0 }, Assert.IsType<object?[]>(block.F["entries"]));
    }

    [Fact]
    public void ParsesStandardKey37102WithLatticeAndOwnerEdits()
    {
        var text = Header("SCH_3701153_37102", modeller: ": TRANSMIT FILE created by modeller version 3701153")
            + "12 1 3150 0 0 0 0 0 0 0 0 3 1e3 1e-8 0 0 0 2 0 1 1 5 0 6 7 8 0 0 9 10 11 0 0 0 0 0 0 0 "
            + "19 14 1 0 1 0 0 5 9 S12 "
            + "80 1 10 0 11 8001 0 0 0 0 0 0 0 0 0 TTTTTTTTTTTTTTTTF1 1 0 ";
        var x = Parse(text);
        var body = x.Nodes[1];
        Assert.Equal("BODY", body.Name);
        Assert.Equal(36, body.F.Count);
        Assert.Null(body.F["construction_lattice"]);
        Assert.Null(body.F["boundary_lattice"]);
        Assert.Null(body.F["container_ref"]);
        Assert.Equal(1.0, body.F["nom_geom_state"]);
        Assert.Equal(5.0, body.F["shell"]);
        Assert.Equal(0.0, body.F["index_origin"]);
        Assert.Equal(0.0, body.F["min_local_id"]);
        Assert.Null(body.F["mesh_offset_ref"]);
        var region = x.Nodes[14];
        Assert.Equal("REGION", region.Name);
        Assert.Equal(9, region.F.Count);
        Assert.Equal(9.0, region.F["frame_ref"]);
        Assert.Equal("S", region.F["type"]);
        Assert.Equal(12.0, region.F["owner_ref"]);
        var def = x.Nodes[10];
        Assert.Equal("ATTRIB_DEF", def.Name);
        Assert.Equal(7, def.F.Count);
        Assert.Null(def.F["field_names"]);
        var owners = Assert.IsType<object?[]>(def.F["allowed_owners"]);
        Assert.Equal(17, owners.Length);
        Assert.True(Assert.IsType<bool>(owners[0]));
        Assert.False(Assert.IsType<bool>(owners[16]));
        Assert.Equal(new object?[] { 1.0 }, Assert.IsType<object?[]>(def.F["fields"]));
        Assert.False(def.F.ContainsKey("legal_owners"));
    }

    [Fact]
    public void ParsesStandardKey32001OpeningNodeAndEditedLimitAndIntersection()
    {
        var text = Header("SCH_3200000_32001", modeller: ": TRANSMIT FILE created by modeller version 3300000")
            + "3 1 0 0 0 0 0 2 3 4 "
            + "41 1 7 PF1 2 3 "
            + "38 20 1 0 0 0 0 0 +21 22 0 0 0 204 "
            + "1 0 ";
        var x = Parse(text);
        var opening = x.Nodes[1];
        Assert.Equal("OBSERVED_OPENING", opening.Name);
        Assert.Equal(8, opening.F.Count);
        Assert.Equal(0.0, opening.F["local_id"]);
        Assert.Null(opening.F["observed_pointer_1"]);
        Assert.Equal(2.0, opening.F["observed_body_1"]);
        Assert.Equal(4.0, opening.F["observed_body_3"]);
        var limit = x.Nodes[7];
        Assert.Equal("LIMIT", limit.Name);
        Assert.Equal(3, limit.F.Count);
        Assert.Equal("P", limit.F["type"]);
        Assert.Equal("F", limit.F["limit_state"]);
        var hvec = Assert.IsType<object?[]>(limit.F["hvec"]);
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.IsType<double[]>(hvec[0]));
        var inter = x.Nodes[20];
        Assert.Equal("INTERSECTION", inter.Name);
        Assert.Equal(12, inter.F.Count);
        Assert.Equal("+", inter.F["sense"]);
        Assert.Equal(new object?[] { 21.0, 22.0 }, Assert.IsType<object?[]>(inter.F["surface"]));
        Assert.Equal(204.0, inter.F["intersection_data"]);
    }

    [Fact]
    public void ExplainsWhatItCannotParse()
    {
        const string embedded = "SCH_3000000_30000_13006";
        Assert.Throws<XtError>(() => Parse("X" + Header("SCH_3000000_13006") + "1 0 "));
        var schemaError = Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_28000") + "1 0 "));
        Assert.Contains("schema", schemaError.Message);
        var baseError = Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_30000_12006", maxType: 205) + "1 0 "));
        Assert.Contains("schema", baseError.Message);
        // Missing header end marker.
        Assert.Throws<XtError>(() => Parse("**PART1;FORMAT=text;\n" + Header("SCH_3000000_13006") + "1 0 "));
        // Missing terminator.
        Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_13006") + "2 3 1 abc"));
        // Data after the terminator.
        Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_13006") + "2 3 1 abc1 0 X"));
        // Non-zero termination index.
        Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_13006") + "2 3 1 abc1 5 "));
        // Repeated node index.
        Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_13006") + "2 3 1 abc2 1 1 d1 0 "));
        // Node type above the embedded schema maximum.
        Assert.Throws<XtError>(() => Parse(Header(embedded, maxType: 205) + "206 255 3 1 abc1 0 "));
        // Tabs are rejected in numeric fields.
        Assert.Throws<XtError>(() => Parse(Header("SCH_3000000_13006") + "2 3\t 1 abc1 0 "));
        // A \\9 run may not run into the next value.
        var schema = Str("SPACE") + Str("") + Field("text", 0, 0, "c");
        var bad = Header(embedded, maxType: 205) + "205 1 " + schema + "1 \\9 1 0 ";
        Assert.Throws<XtError>(() => Parse(bad));
    }

    [Fact]
    public void RejectsMalformedDeltasAndFullDefinitions()
    {
        var header = Header("SCH_3000000_30000_13006", maxType: 255);
        // Delta with a copy after base fields were exhausted.
        Assert.Throws<XtError>(() => Parse(header + "82 2 CC" + "Z" + "1 1 1 0 "));
        // Delta whose declarations do not match the marker.
        Assert.Throws<XtError>(() => Parse(header + "82 2 CZ1 1 1 0 "));
        // Delta that appends before the base fields are exhausted.
        Assert.Throws<XtError>(() => Parse(header + "82 2 A" + Field("x", 0, 1, "u", true) + "Z" + "1 1 1 0 "));
        // Delta with an unknown opcode.
        Assert.Throws<XtError>(() => Parse(header + "82 1 QZ1 1 1 0 "));
        // A non-final variable field in a full definition.
        var twoVariable = Str("BAD") + Str("") + Field("a", 0, 1, "u", true) + Field("b", 0, 0, "d");
        Assert.Throws<XtError>(() => Parse(header + "204 2 " + twoVariable + "1 1 1 0 "));
        // An unknown field code.
        Assert.Throws<XtError>(() => Parse(header + "204 1 " + Str("BAD") + Str("") + Field("a", 0, 0, "z") + "1 1 1 0 "));
        // A full definition whose name is empty.
        Assert.Throws<XtError>(() => Parse(header + "204 1 " + Str("") + Str("x") + Field("a", 0, 0, "d") + "1 1 1 0 "));
    }

    // ---- Round trip: a binary SolidWorks part's node graph written as X_T text ----

    private sealed record BaseField(string Name, char Code, bool Transmitted, uint Count);

    private sealed record BaseType(string Name, List<BaseField> Fields)
    {
        public bool Variable => Fields.Count > 0 && Fields[^1].Count == 1;
    }

    private static Dictionary<int, BaseType> LoadBaseCatalog() => LoadCatalog("BkCad.ThreeD.Formats.Sldprt.sch_13006.s_t");

    private static Dictionary<int, BaseType> LoadCatalog(string resource)
    {
        var asm = typeof(XtText).Assembly;
        using var s = asm.GetManifestResourceStream(resource)!;
        using var r = new StreamReader(s);
        var lines = r.ReadToEnd().Split('\n');
        var nodeRe = new Regex("^([0-9]+) ([A-Z0-9_]+); ([^;]*); ([0-9]+) ([0-9]+) ([0-9]+)$");
        var fieldRe = new Regex("^([A-Za-z][A-Za-z0-9_]*); ([a-z]); ([0-9]+) ([0-9]+) ([0-9]+)$");
        var map = new Dictionary<int, BaseType>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = nodeRe.Match(lines[i].TrimEnd('\r', ' '));
            if (!m.Success) continue;
            var count = int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
            var fields = new List<BaseField>();
            for (var j = 1; j <= count; j++)
            {
                var fm = fieldRe.Match(lines[i + j].TrimEnd('\r', ' '));
                if (!fm.Success) break;
                var transmitted = fm.Groups[3].Value != "0";
                var ec = uint.Parse(fm.Groups[5].Value, CultureInfo.InvariantCulture);
                if (!transmitted && ec != 1) continue;
                fields.Add(new BaseField(fm.Groups[1].Value, fm.Groups[2].Value[0], transmitted, ec));
            }
            map[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = new BaseType(m.Groups[2].Value, fields);
            i += count;
        }
        return map;
    }

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture) + " ";

    private static string EncodeChars(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s) sb.Append(EncodeChar(ch));
        return sb.ToString();
    }

    private static string EncodeChar(char ch)
    {
        return ch switch
        {
            '\0' => "\\0",
            '\r' => "\\n",
            '\n' => "\\r",
            '\\' => "\\\\",
            _ => ch.ToString(),
        };
    }

    private static string EncodeOne(char code, object? v)
    {
        switch (code)
        {
            case 'u': return Num(Assert.IsType<double>(v));
            case 'c': return EncodeChar(Assert.IsType<string>(v)[0]);
            case 'l': return (bool)v! ? "T" : "F";
            case 'n':
            case 'd':
            case 't': return v is double d ? Num(Math.Truncate(d)) : "?";
            case 'w': return ((int)Assert.IsType<string>(v)[0]).ToString(CultureInfo.InvariantCulture) + " ";
            case 'p': return v is double p ? Num(Math.Truncate(p)) : "0 ";
            case 'f': return v is double f ? Num(f) : "?";
            case 'i':
            case 'v':
            case 'h':
            case 'b':
            {
                var a = Assert.IsType<double[]>(v);
                if (a.All(double.IsNaN)) return "?";
                var sb = new StringBuilder();
                foreach (var x in a)
                {
                    if (double.IsNaN(x)) throw new InvalidOperationException("partial null composite");
                    sb.Append(Num(x));
                }
                return sb.ToString();
            }
        }
        throw new InvalidOperationException($"field code {code}");
    }

    private static string EncodeElements(char code, object? value, int count)
    {
        if (code == 'c') return EncodeChars(Assert.IsType<string>(value));
        if (code == 'w')
        {
            var s = Assert.IsType<string>(value);
            var sb = new StringBuilder();
            foreach (var ch in s) sb.Append(((int)ch).ToString(CultureInfo.InvariantCulture)).Append(' ');
            return sb.ToString();
        }
        var list = Assert.IsType<object?[]>(value);
        if (list.Length != count) throw new InvalidOperationException("variable length mismatch");
        var text = new StringBuilder();
        foreach (var item in list) text.Append(EncodeOne(code, item));
        return text.ToString();
    }

    private static int ElementCount(char code, object? value)
    {
        if (code is 'c' or 'w') return Assert.IsType<string>(value).Length;
        return Assert.IsType<object?[]>(value).Length;
    }

    private sealed record FieldSpec(string Name, char Code, uint Count, bool Variable);

    private static char InferCode(object? value)
    {
        switch (value)
        {
            case null: return 'p';
            case bool: return 'l';
            case double: return 'f';
            case string s: return s.All(ch => ch >= 32 && ch < 127) ? 'c' : 'w';
            case double[] a:
                return a.Length switch
                {
                    2 => 'i',
                    3 => 'v',
                    6 => 'b',
                    _ => throw new InvalidOperationException($"unexpected composite of {a.Length}"),
                };
            case object?[] list when list.Length > 0:
                return InferCode(list[0] is double[] nested ? (object)nested : list[0]);
            default: return 'f';
        }
    }

    // The binary stream may redefine a node type by delta, so the layout follows the
    // parsed node's own field order while types and codes come from the base catalog.
    private static List<FieldSpec> LayoutOf(BaseType def, XtNode node)
    {
        var known = def.Fields.ToDictionary(f => f.Name);
        var keys = node.F.Keys.ToList();
        var specs = new List<FieldSpec>();
        for (var i = 0; i < keys.Count; i++)
        {
            var value = node.F[keys[i]];
            var last = i == keys.Count - 1;
            if (!known.TryGetValue(keys[i], out var bf))
            {
                if (last && def.Variable)
                {
                    specs.Add(new FieldSpec(keys[i], InferCode(value), 1, true));
                    continue;
                }
                uint inferred;
                if (value is object?[] inferredList)
                {
                    if (inferredList.Length <= 1) throw new InvalidOperationException("unexpected fixed array size");
                    inferred = (uint)inferredList.Length;
                }
                else if (value is string inferredString && inferredString.Length != 1)
                {
                    inferred = (uint)inferredString.Length;
                }
                else
                {
                    inferred = 0;
                }
                specs.Add(new FieldSpec(keys[i], InferCode(value), inferred, false));
                continue;
            }
            if (last && def.Variable)
            {
                specs.Add(new FieldSpec(bf.Name, bf.Code, 1, true));
                continue;
            }
            uint count;
            if (value is object?[] list)
            {
                if (list.Length <= 1) throw new InvalidOperationException("unexpected fixed array size");
                count = (uint)list.Length;
            }
            else if (value is string s && s.Length != 1)
            {
                count = (uint)s.Length;
            }
            else
            {
                count = 0;
            }
            specs.Add(new FieldSpec(bf.Name, bf.Code, count, false));
        }
        return specs;
    }

    private static string WriteTextTransmit(XtTransmit x)
    {
        var catalog = LoadBaseCatalog();
        var schema = "SCH_3500000_35000_13006";
        const string modeller = ": TRANSMIT FILE created by modeller version 3500000";
        var maxType = x.Nodes.Values.Select(n => n.Type).DefaultIfEmpty(1).Max() + 1;
        var sb = new StringBuilder();
        sb.Append("**PART1;FORMAT=text;\r\n**PART2;MC=evms;\r\n**END_OF_HEADER****\r\n");
        sb.Append('T');
        sb.Append(modeller.Length).Append(' ').Append(modeller);
        sb.Append(schema.Length).Append(' ').Append(schema);
        sb.Append(maxType).Append(" 0 ");
        var layouts = new Dictionary<int, List<FieldSpec>>();
        foreach (var node in x.Nodes.Values)
        {
            if (!catalog.TryGetValue(node.Type, out var def)) throw new InvalidOperationException($"unknown type {node.Type}");
            sb.Append(node.Type).Append(' ');
            if (!layouts.TryGetValue(node.Type, out var layout))
            {
                layout = LayoutOf(def, node);
                layouts[node.Type] = layout;
                var same = layout.Count == def.Fields.Count && layout.Zip(def.Fields).All(p =>
                    p.First.Name == p.Second.Name && p.First.Code == p.Second.Code && p.First.Count == p.Second.Count);
                if (same)
                {
                    sb.Append("255 ");
                }
                else
                {
                    // Known types are redefined by a delta: drop the base fields, then append these.
                    sb.Append(layout.Count).Append(' ');
                    for (var d = 0; d < def.Fields.Count; d++) sb.Append('D');
                    foreach (var spec in layout)
                    {
                        sb.Append('A').Append(Str(spec.Name)).Append("0 ").Append(spec.Count).Append(' ').Append(Str(spec.Code.ToString()));
                        if (spec.Count == 1) sb.Append('T');
                    }
                    sb.Append('Z');
                }
            }
            var lastSpec = layout.Count > 0 ? layout[^1] : null;
            var varLen = 0;
            if (lastSpec is { Variable: true })
            {
                varLen = ElementCount(lastSpec.Code, node.F[lastSpec.Name]);
                sb.Append(varLen).Append(' ');
            }
            sb.Append(node.Id).Append(' ');
            foreach (var spec in layout)
            {
                var value = node.F[spec.Name];
                if (spec.Variable) sb.Append(EncodeElements(spec.Code, value, varLen));
                else if (spec.Count == 0) sb.Append(EncodeOne(spec.Code, value));
                else sb.Append(EncodeElements(spec.Code, value, (int)spec.Count));
            }
        }
        sb.Append("1 0 ");
        return sb.ToString();
    }

    private static string DefaultToken(char code) => code switch
    {
        'p' or 'f' or 'd' or 'n' or 't' or 'u' => "0 ",
        'l' => "F",
        'c' => "=",
        'w' => "32 ",
        'i' or 'v' or 'h' or 'b' => "?",
        _ => throw new InvalidOperationException($"no V30 default for field code {code}"),
    };

    private static string WriteV30TextTransmit(XtTransmit x)
    {
        var catalog = LoadCatalog("BkCad.ThreeD.Formats.Sldprt.sch_30000.s_t");
        const string schema = "SCH_3000000_30000";
        const string modeller = ": TRANSMIT FILE created by modeller version 3300000";
        var sb = new StringBuilder();
        sb.Append("**PART1;FORMAT=text;\r\n**PART2;MC=evms;\r\n**END_OF_HEADER****\r\n");
        sb.Append('T');
        sb.Append(modeller.Length).Append(' ').Append(modeller);
        sb.Append(schema.Length).Append(' ').Append(schema);
        sb.Append("0 ");
        foreach (var node in x.Nodes.Values.OrderBy(n => n.Id))
        {
            if (!catalog.TryGetValue(node.Type, out var def))
            {
                // WORLD is the root record and is not referenced by the body graph.
                if (node.Type == 101) continue;
                throw new InvalidOperationException($"unknown V30 type {node.Type}");
            }
            sb.Append(node.Type).Append(' ');
            var varLen = 0;
            if (def.Variable)
            {
                var last = def.Fields[^1];
                varLen = ElementCount(last.Code, node.F[last.Name]);
                sb.Append(varLen).Append(' ');
            }
            sb.Append(node.Id).Append(' ');
            for (var i = 0; i < def.Fields.Count; i++)
            {
                var f = def.Fields[i];
                if (!node.F.TryGetValue(f.Name, out var value))
                {
                    if (f.Count != 0) throw new InvalidOperationException($"missing V30 array field {f.Name} on {def.Name}");
                    sb.Append(DefaultToken(f.Code));
                    continue;
                }
                if (i == def.Fields.Count - 1 && def.Variable) sb.Append(EncodeElements(f.Code, value, varLen));
                else if (f.Count == 0) sb.Append(EncodeOne(f.Code, value));
                else sb.Append(EncodeElements(f.Code, value, (int)f.Count));
            }
        }
        sb.Append("1 0 ");
        return sb.ToString();
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "sldprt", name));

    private static XtTransmit FixtureBody(string file)
    {
        var ts = Container.FindTransmits(Container.ReadStreams(Fixture(file)).Streams)
            .Where(t => t.Kind != "deltas" && !Regex.IsMatch(t.Stream, "GhostPartition|ResolvedFeatures")).ToList();
        var cands = new List<(int Config, bool Partition, XtTransmit X)>();
        foreach (var t in ts)
        {
            XtTransmit x;
            try { x = Xt.ParseTransmit(t.Data); } catch { continue; }
            if (x.Nodes.Values.Any(n => n.Name == "FACE"))
            {
                var m = Regex.Match(t.Stream, "Config-([0-9]+)-");
                cands.Add((m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0, t.Stream.EndsWith("Partition"), x));
            }
        }
        var config = cands.Min(c => c.Config);
        var chosen = cands.Where(c => c.Config == config).ToList();
        if (chosen.Any(c => c.Partition)) chosen = chosen.Where(c => c.Partition).ToList();
        return chosen[0].X;
    }

    private static BuildResult ImportStepResult(string step)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "" } },
            Blobs = new() { ["b"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok);
        return res;
    }

    private static (double Volume, int Faces) ImportStep(string step)
    {
        var b = new ModelBuilder();
        var res = b.Build(new BuildRequest
        {
            Features = new List<Feature> { new ImportFeature { Id = "i", Name = "i", Format = "step", Blob = "b", FileName = "" } },
            Blobs = new() { ["b"] = step },
            Quality = 0,
        });
        Assert.True(res.Status[0].Ok);
        return (b.MassProperties()!.Volume, res.Faces.Count);
    }

    [Fact]
    public void OpensSyntheticParasolidBodiesWrittenAsText()
    {
        var cases = new (string File, int Faces, double Volume)[]
        {
            ("cube-hole-sw2022.sldprt", 7, 1000 - Math.PI * 2.5 * 2.5 * 10),
            ("cube-shell-sw2011.sldprt", 11, 424),
            ("cylinders-crossed-sw2022.sldprt", 8, 2474.926),
            ("loft-spline-sw2022.sldprt", 6, 739.805),
        };
        foreach (var (file, faces, volume) in cases)
        {
            var ts = Container.FindTransmits(Container.ReadStreams(Fixture(file)).Streams)
                .Where(t => t.Kind != "deltas" && !Regex.IsMatch(t.Stream, "GhostPartition|ResolvedFeatures")).ToList();
            var cands = new List<(int Config, bool Partition, XtTransmit X)>();
            foreach (var t in ts)
            {
                XtTransmit x;
                try { x = Xt.ParseTransmit(t.Data); } catch { continue; }
                if (x.Nodes.Values.Any(n => n.Name == "FACE"))
                {
                    var m = Regex.Match(t.Stream, "Config-([0-9]+)-");
                    cands.Add((m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0, t.Stream.EndsWith("Partition"), x));
                }
            }
            var config = cands.Min(c => c.Config);
            var chosen = cands.Where(c => c.Config == config).ToList();
            if (chosen.Any(c => c.Partition)) chosen = chosen.Where(c => c.Partition).ToList();
            var text = WriteTextTransmit(chosen[0].X);
            var r = Parasolid.XtToStep(Encoding.ASCII.GetBytes(text), file.Replace(".sldprt", ".x_t"));
            Assert.Contains("Converted from a Parasolid X_T file", r.Step);
            Assert.Equal(1, r.Solids);
            Assert.Equal(0, r.Sheets);
            Assert.Equal(faces, r.Faces);
            Assert.Equal(0, r.Skipped);
            var got = ImportStep(r.Step);
            Assert.Equal(faces, got.Faces);
            H.CloseTo(volume, got.Volume, 2);
        }
    }

    [Fact]
    public void OpensSyntheticV30ParasolidBodiesWrittenAsText()
    {
        var cases = new (string File, int Faces, double Volume)[]
        {
            ("cube-hole-sw2022.sldprt", 7, 1000 - Math.PI * 2.5 * 2.5 * 10),
            ("cube-shell-sw2011.sldprt", 11, 424),
            ("cylinders-crossed-sw2022.sldprt", 8, 2474.926),
            ("loft-spline-sw2022.sldprt", 6, 739.805),
        };
        foreach (var (file, faces, volume) in cases)
        {
            var ts = Container.FindTransmits(Container.ReadStreams(Fixture(file)).Streams)
                .Where(t => t.Kind != "deltas" && !Regex.IsMatch(t.Stream, "GhostPartition|ResolvedFeatures")).ToList();
            var cands = new List<(int Config, bool Partition, XtTransmit X)>();
            foreach (var t in ts)
            {
                XtTransmit x;
                try { x = Xt.ParseTransmit(t.Data); } catch { continue; }
                if (x.Nodes.Values.Any(n => n.Name == "FACE"))
                {
                    var m = Regex.Match(t.Stream, "Config-([0-9]+)-");
                    cands.Add((m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0, t.Stream.EndsWith("Partition"), x));
                }
            }
            var config = cands.Min(c => c.Config);
            var chosen = cands.Where(c => c.Config == config).ToList();
            if (chosen.Any(c => c.Partition)) chosen = chosen.Where(c => c.Partition).ToList();
            var text = WriteV30TextTransmit(chosen[0].X);
            var r = Parasolid.XtToStep(Encoding.ASCII.GetBytes(text), file.Replace(".sldprt", ".x_t"));
            Assert.Contains("Converted from a Parasolid X_T file", r.Step);
            Assert.Equal(1, r.Solids);
            Assert.Equal(0, r.Sheets);
            Assert.Equal(faces, r.Faces);
            Assert.Equal(0, r.Skipped);
            var got = ImportStep(r.Step);
            Assert.Equal(faces, got.Faces);
            H.CloseTo(volume, got.Volume, 2);
        }
    }

    [Fact]
    public void OpensParasolidAssemblyAsPlacedProductsWithNames()
    {
        var x = FixtureBody("cube-hole-sw2022.sldprt");
        var bodyId = x.Nodes.Values.First(n => n.Name == "BODY").Id;

        var baseText = WriteTextTransmit(x);
        var baseImport = Parasolid.XtToStep(Encoding.ASCII.GetBytes(baseText), "cube.x_t");
        var baseRes = ImportStepResult(baseImport.Step);
        var local = baseRes.Bbox!;

        var catalog = LoadBaseCatalog();
        int TypeOf(string typeName) => catalog.Single(kv => kv.Value.Name == typeName).Key;
        var attributes = x.Nodes.Values.First(n => n.Name == "ATTRIBUTE");
        var attribDefs = x.Nodes.Values.First(n => n.Name == "ATTRIB_DEF");
        var nextId = x.Nodes.Keys.Max() + 1;

        XtNode Add(string typeName, Dictionary<string, object?> fields)
        {
            var node = new XtNode { Type = TypeOf(typeName), Name = typeName, Id = nextId++, F = fields };
            x.Nodes[node.Id] = node;
            return node;
        }

        XtNode AddLike(XtNode template, string typeName, params (string Key, object? Value)[] overrides)
        {
            var fields = new Dictionary<string, object?>(template.F);
            foreach (var (key, value) in overrides) fields[key] = value;
            return Add(typeName, fields);
        }

        var asmRoot = Add("ASSEMBLY", new() { ["ref_instance"] = null, ["sub_instance"] = null });
        var asmSub = Add("ASSEMBLY", new() { ["ref_instance"] = null, ["sub_instance"] = null });
        var identity = new object?[] { 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0 };
        var trSub = Add("TRANSFORM", new()
        {
            ["rotation_matrix"] = identity,
            ["translation_vector"] = new double[] { 0.125, 0, 0 },
        });
        var trFirst = Add("TRANSFORM", new()
        {
            ["rotation_matrix"] = identity,
            ["translation_vector"] = new double[] { 0, 0, 0 },
        });
        var trSecond = Add("TRANSFORM", new()
        {
            ["rotation_matrix"] = new object?[] { 0.0, -1.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0 },
            ["translation_vector"] = new double[] { 0.0625, 0.03125, 0.015625 },
        });
        var instSub = Add("INSTANCE", new()
        {
            ["part"] = (double)asmSub.Id,
            ["transform"] = (double)trSub.Id,
            ["assembly"] = (double)asmRoot.Id,
            ["next_in_part"] = null,
        });
        var instFirst = Add("INSTANCE", new()
        {
            ["part"] = (double)bodyId,
            ["transform"] = (double)trFirst.Id,
            ["assembly"] = (double)asmSub.Id,
            ["next_in_part"] = null,
        });
        var instSecond = Add("INSTANCE", new()
        {
            ["part"] = (double)bodyId,
            ["transform"] = (double)trSecond.Id,
            ["assembly"] = (double)asmSub.Id,
            ["next_in_part"] = null,
        });
        instFirst.F["next_in_part"] = (double)instSecond.Id;
        asmRoot.F["sub_instance"] = (double)instSub.Id;
        asmSub.F["ref_instance"] = (double)instSub.Id;
        asmSub.F["sub_instance"] = (double)instFirst.Id;

        var nameId = Add("ATT_DEF_ID", new() { ["string"] = "SDL/TYSA_NAME" });
        var nameDef = AddLike(attribDefs, "ATTRIB_DEF", ("identifier", (double)nameId.Id));
        var cubeChars = Add("CHAR_VALUES", new() { ["values"] = "Cube" });
        AddLike(attributes, "ATTRIBUTE",
            ("definition", (double)nameDef.Id),
            ("owner", (double)bodyId),
            ("fields", new object?[] { (double)cubeChars.Id }));
        var subChars = Add("CHAR_VALUES", new() { ["values"] = "Sub" });
        AddLike(attributes, "ATTRIBUTE",
            ("definition", (double)nameDef.Id),
            ("owner", (double)asmSub.Id),
            ("fields", new object?[] { (double)subChars.Id }));

        var r = Parasolid.XtToStep(Encoding.ASCII.GetBytes(WriteTextTransmit(x)), "sample.x_t");
        Assert.True(AssemblyModel.MayContainAssembly(r.Step));
        Assert.Equal(1, r.Solids);
        Assert.Equal(0, r.Sheets);
        Assert.Equal(baseImport.Faces, r.Faces);
        Assert.Equal(0, r.Skipped);

        var model = AssemblyModel.Read(r.Step);
        Assert.NotNull(model);
        Assert.True(model!.IsAssembly);
        Assert.Equal("sample", model.RootName);
        var sub = Assert.Single(model.Root.Children);
        Assert.True(sub.IsAssembly);
        Assert.Equal("Sub", sub.Name);
        Assert.Equal(2, sub.Children.Count);
        Assert.All(sub.Children, leaf =>
        {
            Assert.False(leaf.IsAssembly);
            Assert.Equal("Cube", leaf.Name);
            Assert.True(leaf.HasGeometry);
        });
        Assert.Equal(2, model.Leaves.Count);

        var builder = new ModelBuilder();
        var res = builder.BuildAssembly(model, _ => true, 0, Quat.Identity, Vec3.Zero, "f1");
        Assert.True(res.Status[0].Ok);
        Assert.Equal(baseRes.Faces.Count * 2, res.Faces.Count);
        var box = res.Bbox!;
        // Subassembly offsets by (125, 0, 0) mm; the second cube is rotated 90° about Z
        // (x, y) -> (-y, x) and offset by (62.5, 31.25, 15.625) mm in the subassembly.
        double x0 = local.Min.X, x1 = local.Max.X, y0 = local.Min.Y, y1 = local.Max.Y, z0 = local.Min.Z, z1 = local.Max.Z;
        H.CloseTo(Math.Min(x0 + 125, -y1 + 187.5), box.Min.X, 3);
        H.CloseTo(Math.Max(x1 + 125, -y0 + 187.5), box.Max.X, 3);
        H.CloseTo(Math.Min(y0, x0 + 31.25), box.Min.Y, 3);
        H.CloseTo(Math.Max(y1, x1 + 31.25), box.Max.Y, 3);
        H.CloseTo(Math.Min(z0, z0 + 15.625), box.Min.Z, 3);
        H.CloseTo(Math.Max(z1, z1 + 15.625), box.Max.Z, 3);
    }
}
