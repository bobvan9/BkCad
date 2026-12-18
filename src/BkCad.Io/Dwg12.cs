// Reads AutoCAD R12 (AC1009) DWG files directly into the BkCad drawing model.
// These drawings predate handles and the R13+ bit-stream layout: the header is
// fixed-size, tables are arrays of fixed-size records, and entities are stored
// as byte-aligned records (type, flags, size) with an optional JUMP chain to an
// extra entities section. The layout follows the public AC1009 format
// description and ACadSharp's MIT-licensed R12 reader.

using System.Buffers.Binary;
using System.Text;
using BkCad.Core;
using CoreEntity = BkCad.Core.Entity;

namespace BkCad.Io;

internal static class Dwg12
{
    private const string Signature = "AC1009";

    static Dwg12() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Imports a file when it is an R12 drawing; returns false for other files.</summary>
    public static bool TryImportFile(string path, out Drawing? drawing, ImportReport? report = null)
    {
        drawing = null;
        using (var stream = File.OpenRead(path))
        {
            Span<byte> signature = stackalloc byte[Signature.Length];
            if (stream.Read(signature) != signature.Length ||
                !signature.SequenceEqual(Encoding.ASCII.GetBytes(Signature)))
                return false;
        }
        drawing = new Reader(File.ReadAllBytes(path)).Read(report, Path.GetDirectoryName(Path.GetFullPath(path)));
        return true;
    }

    private sealed class Reader
    {
        private const int HeaderVariablesOffset = 0x5E;
        private const int CodePageOffset = 0x3F9;

        // Indexed by the R12 DWGCODEPAGE value; zero means unknown.
        private static readonly int[] CodePages =
        [
            0, 20127, 28591, 28592, 28593, 28594, 28595, 28596, 28597, 28598, 28599,
            437, 850, 852, 855, 857, 860, 861, 863, 864, 865, 869, 932, 10000, 950,
            949, 1361, 866, 1250, 1251, 1252, 936, 1253, 1254, 1255, 1256, 1257, 874,
            932, 936, 949, 950, 1361, 1200, 1258,
        ];

        private readonly byte[] _data;
        private int _pos;
        private Encoding _encoding = Encoding.GetEncoding(1252);
        private ImportReport? _report;

        private readonly Dictionary<string, TableDescriptor> _tables = new(StringComparer.OrdinalIgnoreCase);
        private Section _entitiesSection;
        private Section _blocksSection;
        private Section _extrasSection;
        private int _headerVariableCount;

        private readonly List<LayerEntry?> _layers = [];
        private readonly List<LinetypeEntry?> _linetypes = [];
        private readonly List<StyleEntry?> _styles = [];
        private readonly List<DimStyleEntry?> _dimStyles = [];
        private readonly List<BlockRecordEntry?> _blockRecords = [];
        private readonly List<Block> _blocks = [];

        private readonly List<CoreEntity> _entities = [];

        private double _ltscale = 1;
        private double _textHeight = 2.5;
        private short _currentLayer;
        private string _linearFormat = "decimal";
        private int _linearPrecision = 4;
        private string _angularFormat = "deg";
        private int _angularPrecision;
        private short _currentTextStyle;
        private int _currentColor = Schema.ColorByLayer;
        private short _currentLinetype;
        private int _pointMode;
        private double _pointSize;
        private short _currentDimStyle = -1;

        public Reader(byte[] data) => _data = data;

        public Drawing Read(ImportReport? report = null, string? drawingDirectory = null)
        {
            _report = report;
            ReadFileHeader();
            ReadHeaderVariables();
            ReadLinetypes();
            ReadLayers();
            ReadTextStyles();
            ReadDimensionStyles();
            ReadBlockRecords();
            ReadBlocks();
            ReadModelEntities();
            var d = BuildDrawing();
            if (report != null)
                ImportFonts.ReportMissingFonts(report, d, drawingDirectory,
                    _styles.Where(s => s != null).Select(s => (s!.Name, s.SourceFont, s.SourceBigFont)));
            return d;
        }

        // File and header ----------------------------------------------------

        private void ReadFileHeader()
        {
            _pos = 0x0C;
            ReadByte();
            ReadInt16();
            ReadInt16();
            _headerVariableCount = ReadInt16();
            ReadByte();

            var entitiesStart = ReadInt32();
            var entitiesEnd = ReadInt32();
            var blocksStart = ReadInt32();
            var blocksSize = ReadInt32() & 0x00FFFFFF;
            var extrasStart = ReadInt32();
            var extrasSize = ReadInt32() & 0x00FFFFFF;

            _entitiesSection = new Section(entitiesStart, entitiesEnd - entitiesStart);
            _blocksSection = new Section(blocksStart, blocksSize);
            _extrasSection = new Section(extrasStart, extrasSize);

            foreach (var name in new[] { "block_record", "layer", "style", "ltype", "view" })
                _tables[name] = ReadTableDescriptor();

            var codePageIndex = 0;
            if (_data.Length >= CodePageOffset + 2)
            {
                _pos = CodePageOffset;
                codePageIndex = ReadInt16();
            }
            if (codePageIndex > 0 && codePageIndex < CodePages.Length && CodePages[codePageIndex] != 0)
            {
                try
                {
                    _encoding = Encoding.GetEncoding(CodePages[codePageIndex]);
                }
                catch (ArgumentException err)
                {
                    Diagnostics.Report($"DWG code page index {codePageIndex} is unavailable; Windows-1252 is used", err);
                    _encoding = Encoding.GetEncoding(1252);
                }
            }
        }

        private TableDescriptor ReadTableDescriptor()
        {
            var itemSize = ReadUInt16();
            var count = ReadUInt16();
            ReadInt16();
            var seeker = ReadInt32();
            return new TableDescriptor(itemSize, count, seeker);
        }

        private void ReadHeaderVariables()
        {
            _pos = HeaderVariablesOffset;
            Skip(24); // INSBASE
            ReadInt16(); // PLINEGEN
            Skip(48); // EXTMIN, EXTMAX
            Skip(32); // LIMMIN, LIMMAX
            Skip(24); // VIEWCTR
            ReadDouble(); // VIEWSIZE
            ReadInt16(); // SNAPMODE
            Skip(16); // SNAPUNIT
            Skip(16); // SNAPBASE
            ReadDouble(); // SNAPANG
            Skip(6); // SNAPSTYLE, SNAPISOPAIR, GRIDMODE
            Skip(16); // GRIDUNIT
            Skip(10); // ORTHOMODE, REGENMODE, FILLMODE, QTEXTMODE, DRAGMODE
            _ltscale = ReadDouble();
            _textHeight = ReadDouble();
            ReadDouble(); // TRACEWID
            _currentLayer = ReadInt16();
            Skip(8); // two unknown longs
            Skip(6); // unknown short, PSLTSCALE, TREEDEPTH
            ReadInt16(); // unknown short
            ReadDouble(); // aspect ratio
            _linearFormat = MapLinearFormat(ReadInt16());
            _linearPrecision = ReadInt16();
            ReadInt16(); // AXISMODE
            Skip(16); // AXISUNIT
            Skip(16); // SKETCHINC, FILLETRAD
            _angularFormat = MapAngularFormat(ReadInt16());
            _angularPrecision = ReadInt16();
            _currentTextStyle = ReadInt16();
            Skip(4); // OSMODE, ATTMODE
            Skip(15); // MENU
            Skip(80); // 10 dimension variables
            Skip(7); // DIMTOL..DIMTAD
            ReadInt16(); // LIMCHECK
            Skip(45); // menu extension
            Skip(16); // ELEVATION, THICKNESS
            Skip(24); // VIEWDIR
            Skip(18 * 8); // six view points
            ReadInt16(); // flag 3d
            ReadInt16(); // BLIPMODE
            ReadByte(); // DIMZIN
            Skip(16); // DIMRND, DIMDLE
            Skip(33); // DIMBLK
            ReadInt16(); // CIRCLEZOOM
            ReadInt16(); // COORDS
            _currentColor = ReadInt16();
            _currentLinetype = ReadInt16();
            Skip(32); // TDCREATE, TDUPDATE, TDINDWG, TDUSRTIMER
            Skip(6); // USRTIMER, FASTZOOM, SKPOLY
            Skip(14); // unknown date
            Skip(8); // ANGBASE
            ReadInt16(); // ANGDIR
            _pointMode = ReadInt16();
            _pointSize = ReadDouble();
            ReadDouble(); // PLINEWID
            Skip(10); // USERI1-5
            Skip(40); // USERR1-5
            Skip(4); // DIMALT, DIMALTD, DIMASO, DIMSHO
            Skip(32); // DIMPOST, DIMAPOST
            Skip(16); // DIMALTF, DIMLFAC
            Skip(8); // SPLINESEGS, SPLFRAME, ATTREQ, ATTDIA
            Skip(16); // CHAMFERA, CHAMFERB
            ReadInt16(); // MIRRTEXT

            _tables["ucs"] = ReadTableDescriptor();
            ReadInt16(); // DWGCODEPAGE
            Skip(12 * 8); // UCSORG, UCSXDIR, UCSYDIR, TARGET
            Skip(4 * 8); // LENSLENGTH, VIEWTWIST, FRONTZ, BACKZ
            ReadInt16(); // VIEWMODE
            ReadByte(); // DIMTOFL
            Skip(66); // DIMBLK1, DIMBLK2
            Skip(3); // DIMSAH, DIMTIX, DIMSOXD
            Skip(8); // DIMTVP
            Skip(33); // unknown text
            ReadInt16(); // HANDLING
            Skip(8); // HANDSEED
            Skip(10); // SURFU, SURFV, SURFTYPE, SURFTAB1, SURFTAB2

            _tables["vport"] = ReadTableDescriptor();
            Skip(8); // FLATLAND, SPLINETYPE, UCSICON, UCSNAME

            if (_headerVariableCount >= 160)
            {
                _tables["appid"] = ReadTableDescriptor();
                ReadInt16(); // WORLDVIEW
            }

            ReadInt16(); // unknown
            ReadInt16(); // unknown
            _tables["dimstyle"] = ReadTableDescriptor();
            _currentDimStyle = ReadInt16();
            Skip(3); // unknown
            Skip(6); // DIMCLRD, DIMCLRE, DIMCLRT
            Skip(8); // SHADEDGE, SHADEDIF, unknown, UNITMODE
            Skip(32); // four unit ratios
            Skip(128); // four unit names
            Skip(8); // DIMTFAC
            Skip(9 * 8); // PUCSORG, PUCSXDIR, PUCSYDIR
            ReadInt16(); // PUCSNAME
            Skip(6); // TILEMODE, PLIMCHECK, unknown
            Skip(48); // PEXTMIN, PEXTMAX
            Skip(32); // PLIMMIN, PLIMMAX
            Skip(24); // PINSBASE

            _tables["vx"] = ReadTableDescriptor();
            ReadInt16(); // MAXACTVP
            ReadDouble(); // DIMGAP
            ReadDouble(); // PELEVATION
            if (_headerVariableCount >= 205)
                ReadInt16(); // VISRETAIN
        }

        private static string MapLinearFormat(short units) => units switch
        {
            1 => "scientific",
            3 => "engineering",
            4 => "architectural",
            5 => "fractional",
            _ => "decimal",
        };

        private static string MapAngularFormat(short units) => units switch
        {
            2 => "grad",
            3 => "rad",
            _ => "deg",
        };

        private void ForEachRecord(string table, Action<int> read)
        {
            if (!_tables.TryGetValue(table, out var d) || d.ItemSize <= 0 || d.Count <= 0 || d.Seeker <= 0)
                return;
            for (var i = 0; i < d.Count; i++)
            {
                var position = (long)d.Seeker + (long)i * d.ItemSize;
                if (position < 0 || position >= _data.Length)
                    throw new InvalidDataException("The DWG file is damaged or incomplete.");
                _pos = (int)position;
                read(i);
            }
        }

        private (byte Flags, string Name) ReadTableEntryHeader()
        {
            var flags = ReadByte();
            var name = ReadFixedText(32);
            ReadInt16(); // used count
            return (flags, name);
        }

        private static bool IsDeletedOrUnnamed(byte flags, string name) =>
            (flags & 0x80) != 0 || string.IsNullOrWhiteSpace(name);

        private void ReadLinetypes()
        {
            ForEachRecord("ltype", _ =>
            {
                var (flags, name) = ReadTableEntryHeader();
                var description = ReadFixedText(48);
                ReadByte(); // alignment
                var dashCount = ReadByte();
                ReadDouble(); // total pattern length
                var pattern = new double[12];
                for (var i = 0; i < pattern.Length; i++)
                    pattern[i] = ReadDouble();
                if (IsDeletedOrUnnamed(flags, name))
                {
                    _linetypes.Add(null);
                    return;
                }
                _linetypes.Add(new LinetypeEntry
                {
                    Name = name,
                    Description = description,
                    Pattern = pattern[..Math.Min((int)dashCount, pattern.Length)],
                });
            });
        }

        private void ReadLayers()
        {
            ForEachRecord("layer", _ =>
            {
                var (flags, name) = ReadTableEntryHeader();
                var color = ReadInt16();
                var linetypeIndex = ReadInt16();
                if (IsDeletedOrUnnamed(flags, name))
                {
                    _layers.Add(null);
                    return;
                }
                _layers.Add(new LayerEntry
                {
                    Name = name,
                    On = color >= 0,
                    Color = Math.Abs((int)color),
                    Linetype = ResolveName(_linetypes, linetypeIndex) ?? "Continuous",
                    Frozen = (flags & 1) != 0,
                    Locked = (flags & 4) != 0,
                });
            });
        }

        private void ReadTextStyles()
        {
            ForEachRecord("style", _ =>
            {
                var (flags, name) = ReadTableEntryHeader();
                var height = ReadDouble();
                var width = ReadDouble();
                var oblique = ReadDouble();
                ReadByte(); // mirror flag
                ReadDouble(); // last height
                var filename = ReadFixedText(64);
                var bigFont = ReadFixedText(64);
                if (IsDeletedOrUnnamed(flags, name))
                {
                    _styles.Add(null);
                    return;
                }
                _styles.Add(new StyleEntry
                {
                    Name = name,
                    Font = IsMonospaceFont(filename) ? "mono" : "sans",
                    Height = height,
                    WidthFactor = width != 0 ? width : 1,
                    Oblique = oblique,
                    SourceFont = filename,
                    SourceBigFont = bigFont,
                });
            });
        }

        private void ReadDimensionStyles()
        {
            ForEachRecord("dimstyle", _ =>
            {
                var (flags, name) = ReadTableEntryHeader();
                var scale = ReadDouble();
                var arrowSize = ReadDouble();
                Skip(7 * 8);
                var textHeight = ReadDouble();
                Skip(5 * 8 + 8 + 6 + 16 + 16 + 33 * 3 + 6 + 8 + 8);
                if (IsDeletedOrUnnamed(flags, name))
                {
                    _dimStyles.Add(null);
                    return;
                }
                _dimStyles.Add(new DimStyleEntry
                {
                    Name = name,
                    Scale = scale > 0 ? scale : 1,
                    ArrowSize = arrowSize,
                    TextHeight = textHeight > 0 ? textHeight : 2.5,
                });
            });
        }

        private void ReadBlockRecords()
        {
            ForEachRecord("block_record", index =>
            {
                var (flags, name) = ReadTableEntryHeader();
                var address = ReadUInt32();
                if (IsDeletedOrUnnamed(flags, name))
                {
                    _blockRecords.Add(null);
                    return;
                }
                if ((flags & 0x01) != 0 && name.Length == 2)
                    name += index;
                _blockRecords.Add(new BlockRecordEntry(name, address));
            });
        }

        // Blocks and entities ------------------------------------------------

        private void ReadBlocks()
        {
            foreach (var record in _blockRecords)
            {
                if (record == null || record.Name.StartsWith('*')) continue;
                var start = ResolveBlockAddress(record.Address);
                if (!_blocksSection.Contains(start)) continue;

                var block = new Block { Name = record.Name };
                var target = new EntityTarget(block);
                ReadEntitySequence(start, -1, target);
                block.Entities.AddRange(target.Entities);
                _blocks.Add(block);
            }
        }

        private void ReadModelEntities()
        {
            if (_entitiesSection.Start <= 0 || _entitiesSection.Size <= 0) return;
            var target = new EntityTarget(null);
            ReadEntitySequence(_entitiesSection.Start, (long)_entitiesSection.Start + _entitiesSection.Size, target);
            _entities.AddRange(target.Entities);
        }

        private void ReadEntitySequence(long start, long end, EntityTarget target)
        {
            var visited = new HashSet<long>();
            var position = start;
            var returnPosition = -1L;
            PolylineEntity? activePolyline = null;

            while (position != end)
            {
                if (!IsInSection(position) || !visited.Add(position))
                {
                    if (returnPosition > 0 && visited.Add(returnPosition))
                    {
                        position = returnPosition;
                        returnPosition = -1;
                        continue;
                    }
                    break;
                }
                if (position + 4 > _data.Length) break;

                _pos = (int)position;
                var rawType = ReadByte();
                var flags = ReadByte();
                var size = ReadInt16();
                if (size < 4 || position + size > _data.Length) break;
                var next = position + size;

                if ((rawType & 0x80) != 0)
                {
                    position = next;
                    continue;
                }
                if (rawType == (byte)EntityKind.JUMP)
                {
                    returnPosition = next;
                    position = ResolveJumpAddress(ReadUInt32());
                    continue;
                }

                var type = (EntityKind)rawType;
                if (type == EntityKind.ENDBLK)
                {
                    if (!target.IsModelSpace) break;
                    activePolyline = null;
                    position = next;
                    continue;
                }
                if (type == EntityKind.BLOCK)
                {
                    var header = ReadCommonHeader(type, flags);
                    activePolyline = null;
                    if (!target.IsModelSpace && target.Block != null && !(header.PaperSpace && target.IsModelSpace))
                    {
                        var basePoint = ReadPlanePoint(header);
                        target.Block.Bx = basePoint.X;
                        target.Block.By = basePoint.Y;
                    }
                    position = next;
                    continue;
                }
                if (type == EntityKind.VERTEX)
                {
                    if (activePolyline != null)
                    {
                        var header = ReadCommonHeader(type, flags);
                        if (header.PaperSpace && target.IsModelSpace)
                            _report?.AddSkipped("Paper space objects");
                        else
                            ReadVertex(header, activePolyline);
                    }
                    position = next;
                    continue;
                }
                if (type == EntityKind.SEQEND)
                {
                    activePolyline = null;
                    position = next;
                    continue;
                }

                switch (type)
                {
                    case EntityKind.LINE:
                    case EntityKind.LINE3D:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var a = ReadPoint3D(header);
                        var b = ReadPoint3D(header);
                        if ((header.Options & 0x01) != 0) Skip(24);
                        AddEntity(target, new LineEntity { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y }, header);
                        break;
                    }
                    case EntityKind.POINT:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var location = ReadPoint3D(header);
                        if ((header.Options & 0x01) != 0) Skip(24);
                        if ((header.Options & 0x02) != 0) ReadDouble();
                        AddEntity(target, new PointEntity { X = location.X, Y = location.Y }, header);
                        break;
                    }
                    case EntityKind.CIRCLE:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var center = ReadPlanePoint(header);
                        var radius = ReadDouble();
                        if ((header.Options & 0x01) != 0) Skip(24);
                        AddEntity(target, new CircleEntity { Cx = center.X, Cy = center.Y, R = radius }, header);
                        break;
                    }
                    case EntityKind.ARC:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var center = ReadPlanePoint(header);
                        var radius = ReadDouble();
                        var startAngle = ReadDouble();
                        var endAngle = ReadDouble();
                        if ((header.Options & 0x01) != 0) Skip(24);
                        AddEntity(target, new ArcEntity
                        {
                            Cx = center.X, Cy = center.Y, R = radius,
                            Start = startAngle, End = endAngle,
                        }, header);
                        break;
                    }
                    case EntityKind.TEXT:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var insert = ReadPlanePoint(header);
                        var height = ReadDouble();
                        var value = ReadVariableText();
                        var rotation = 0.0;
                        var widthFactor = 1.0;
                        var oblique = 0.0;
                        var styleIndex = 0;
                        var horizontal = 0;
                        var vertical = 0;
                        if ((header.Options & 0x01) != 0) rotation = ReadDouble();
                        if ((header.Options & 0x02) != 0) widthFactor = ReadDouble();
                        if ((header.Options & 0x04) != 0) oblique = ReadDouble();
                        if ((header.Options & 0x08) != 0) styleIndex = ReadByte();
                        if ((header.Options & 0x10) != 0) ReadByte();
                        if ((header.Options & 0x20) != 0) horizontal = ReadByte();
                        if ((header.Options & 0x40) != 0) ReadPlanePoint(header);
                        if ((header.Options & 0x80) != 0) Skip(24);
                        if ((header.Options & 0x100) != 0) vertical = ReadByte();
                        AddEntity(target, new TextEntity
                        {
                            X = insert.X, Y = insert.Y, H = height, Rot = rotation,
                            Value = value,
                            Style = ResolveName(_styles, styleIndex) ?? "Standard",
                            Halign = horizontal switch { 1 => "center", 2 => "right", _ => "left" },
                            Valign = vertical switch { 1 => "bottom", 2 => "middle", 3 => "top", _ => "baseline" },
                            WidthFactor = widthFactor != 0 ? widthFactor : 1,
                            Oblique = oblique,
                        }, header);
                        break;
                    }
                    case EntityKind.INSERT:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var blockIndex = ReadInt16();
                        var insert = ReadPlanePoint(header);
                        var sx = 1.0;
                        var sy = 1.0;
                        var rotation = 0.0;
                        if ((header.Options & 0x01) != 0) sx = ReadDouble();
                        if ((header.Options & 0x02) != 0) sy = ReadDouble();
                        if ((header.Options & 0x04) != 0) rotation = ReadDouble();
                        if ((header.Options & 0x08) != 0) ReadDouble();
                        if ((header.Options & 0x10) != 0) ReadInt16();
                        if ((header.Options & 0x20) != 0) ReadInt16();
                        if ((header.Options & 0x40) != 0) ReadDouble();
                        if ((header.Options & 0x80) != 0) ReadDouble();
                        if ((header.Options & 0x100) != 0) Skip(24);
                        AddEntity(target, new InsertEntity
                        {
                            Name = ResolveBlockName(blockIndex) ?? "",
                            X = insert.X, Y = insert.Y,
                            Sx = sx != 0 ? sx : 1,
                            Sy = sy != 0 ? sy : 1,
                            Rot = rotation,
                        }, header);
                        break;
                    }
                    case EntityKind.POLYLINE:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var polylineFlags = (header.Options & 0x01) != 0 ? ReadByte() : (byte)0;
                        var startWidth = 0.0;
                        var endWidth = 0.0;
                        if ((header.Options & 0x02) != 0) startWidth = ReadDouble();
                        if ((header.Options & 0x04) != 0) endWidth = ReadDouble();
                        if ((header.Options & 0x08) != 0) Skip(24);
                        if ((header.Options & 0x10) != 0) ReadInt16();
                        if ((header.Options & 0x20) != 0) ReadInt16();
                        if ((header.Options & 0x40) != 0) ReadInt16();
                        if ((header.Options & 0x80) != 0) ReadInt16();
                        if ((header.Options & 0x100) != 0) ReadInt16();

                        // 3D polylines and meshes have no 2D polyline equivalent in BkCad.
                        if ((polylineFlags & (8 | 16 | 64)) != 0)
                        {
                            _report?.AddSkipped("POLYLINE (3D/mesh)");
                            break;
                        }
                        var polyline = new PolylineEntity
                        {
                            Closed = (polylineFlags & 0x01) != 0,
                            Width = startWidth != 0 ? startWidth : endWidth,
                        };
                        AddEntity(target, polyline, header);
                        activePolyline = polyline;
                        break;
                    }
                    case EntityKind.DIMENSION:
                    {
                        var header = ReadCommonHeader(type, flags);
                        activePolyline = null;
                        if (header.PaperSpace && target.IsModelSpace)
                        {
                            _report?.AddSkipped("Paper space objects");
                            break;
                        }
                        var dim = ReadDimension(header);
                        if (dim != null) AddEntity(target, dim, header);
                        else _report?.AddSkipped("DIMENSION (unsupported type)");
                        break;
                    }
                    default:
                        _report?.AddSkipped(Enum.GetName(type) ?? $"Entity type {rawType}");
                        activePolyline = null;
                        break;
                }

                position = next;
                if (position == (long)_extrasSection.Start + _extrasSection.Size && returnPosition > 0)
                {
                    position = returnPosition;
                    returnPosition = -1;
                }
            }
        }

        private CommonHeader ReadCommonHeader(EntityKind type, byte flags)
        {
            var header = new CommonHeader { RawFlags = flags };
            header.LayerIndex = ReadInt16();
            header.Options = (ushort)ReadInt16();

            byte extraFlags = 0;
            if ((flags & 0x40) != 0)
            {
                extraFlags = ReadByte();
                if ((extraFlags & 0x02) != 0)
                {
                    var extendedSize = ReadInt16();
                    Skip(extendedSize);
                }
            }
            if ((flags & 0x01) != 0)
            {
                var color = ReadByte();
                header.Color = color == 0 ? Schema.ColorByBlock : color;
            }
            if ((flags & 0x02) != 0)
            {
                var linetypeIndex = ReadInt16();
                header.Linetype = ResolveName(_linetypes, linetypeIndex)
                    ?? (linetypeIndex == short.MaxValue - 1 ? "ByBlock" : "ByLayer");
            }

            var hasElevation = (flags & 0x04) != 0
                && type is not (EntityKind.LINE or EntityKind.POINT or EntityKind.LINE3D or EntityKind.FACE3D);
            if ((flags & 0x08) != 0) header.Thickness = ReadDouble();
            if (hasElevation) header.Elevation = ReadDouble();
            if ((flags & 0x20) != 0)
            {
                var handleSize = ReadByte();
                Skip(handleSize);
            }
            if ((extraFlags & 0x04) != 0)
            {
                ReadInt16(); // viewport
                header.PaperSpace = true;
            }
            return header;
        }

        private void ReadVertex(CommonHeader header, PolylineEntity polyline)
        {
            var faceRecord = (header.Options & 0x4000) != 0;
            Vec2 location = default;
            if (!faceRecord) location = ReadPlanePoint(header);
            if ((header.Options & 0x01) != 0) ReadDouble(); // start width
            if ((header.Options & 0x02) != 0) ReadDouble(); // end width
            var bulge = (header.Options & 0x04) != 0 ? ReadDouble() : 0;
            if ((header.Options & 0x08) != 0) ReadByte(); // vertex flags
            if ((header.Options & 0x10) != 0) ReadDouble(); // tangent
            for (var i = 0; i < 4; i++)
                if ((header.Options & (0x20 << i)) != 0) ReadInt16();
            if (faceRecord) return;
            polyline.Pts.Add(location.X);
            polyline.Pts.Add(location.Y);
            polyline.Pts.Add(bulge);
        }

        private DimensionEntity? ReadDimension(CommonHeader header)
        {
            ReadInt16(); // block index
            var definitionPoint = Read3Raw();
            var textMiddle = ReadPlanePoint(header); // text middle point
            if ((header.Options & 0x01) != 0) ReadPlanePoint(header); // insertion point
            var flags = (header.Options & 0x02) != 0 ? ReadByte() : 0;
            var text = (header.Options & 0x04) != 0 ? ReadVariableText() : "";
            var point13 = (header.Options & 0x08) != 0 ? Read3Raw() : default;
            var point14 = (header.Options & 0x10) != 0 ? Read3Raw() : default;
            var point15 = (header.Options & 0x20) != 0 ? Read3Raw() : default;
            var point16 = (header.Options & 0x40) != 0 ? ReadPlanePoint3(header) : default;
            if ((header.Options & 0x80) != 0) ReadDouble(); // leader length
            var rotation = (header.Options & 0x100) != 0 ? ReadDouble() : 0;
            if ((header.Options & 0x200) != 0) ReadDouble(); // oblique
            if ((header.Options & 0x400) != 0) ReadDouble(); // text rotation
            if ((header.Options & 0x4000) != 0) Skip(24); // extrusion
            var styleIndex = (header.Options & 0x8000) != 0 ? ReadInt16() : (short)-1;

            var dim = new DimensionEntity
            {
                Text = text,
                Style = ResolveName(_dimStyles, styleIndex) ?? "Standard",
                Lx = definitionPoint.X,
                Ly = definitionPoint.Y,
            };
            switch (flags & 0x0F)
            {
                case 0: // linear
                    dim.DimType = "linear";
                    dim.X1 = point13.X; dim.Y1 = point13.Y;
                    dim.X2 = point14.X; dim.Y2 = point14.Y;
                    dim.Rot = rotation;
                    break;
                case 1: // aligned
                    dim.DimType = "aligned";
                    dim.X1 = point13.X; dim.Y1 = point13.Y;
                    dim.X2 = point14.X; dim.Y2 = point14.Y;
                    break;
                case 2: // angular (2 lines)
                    dim.DimType = "angular";
                    dim.X3 = point15.X; dim.Y3 = point15.Y;
                    dim.X1 = point13.X; dim.Y1 = point13.Y;
                    dim.X2 = point14.X; dim.Y2 = point14.Y;
                    break;
                case 3: // diameter: groups 10 and 15 are the opposite curve points
                    dim.DimType = "diameter";
                    dim.X1 = (definitionPoint.X + point15.X) / 2;
                    dim.Y1 = (definitionPoint.Y + point15.Y) / 2;
                    dim.X2 = point15.X; dim.Y2 = point15.Y;
                    RadialTextLocation(dim, textMiddle);
                    break;
                case 4: // radius: group 10 is the centre, 15 a point on the curve
                    dim.DimType = "radius";
                    dim.X1 = definitionPoint.X; dim.Y1 = definitionPoint.Y;
                    dim.X2 = point15.X; dim.Y2 = point15.Y;
                    RadialTextLocation(dim, textMiddle);
                    break;
                case 5: // angular (3 points)
                    dim.DimType = "angular";
                    dim.X3 = point15.X; dim.Y3 = point15.Y;
                    dim.X1 = point13.X; dim.Y1 = point13.Y;
                    dim.X2 = point14.X; dim.Y2 = point14.Y;
                    break;
                case 6: // ordinate
                    dim.DimType = "ordinate";
                    dim.X1 = point13.X; dim.Y1 = point13.Y;
                    dim.X2 = point14.X; dim.Y2 = point14.Y;
                    dim.OrdAxis = (flags & 0x40) != 0 ? "x" : "y";
                    break;
                default:
                    return null;
            }
            return dim;
        }

        private static void RadialTextLocation(DimensionEntity dim, Vec2 textMiddle)
        {
            if (textMiddle.X == 0 && textMiddle.Y == 0) return;
            dim.Lx = textMiddle.X;
            dim.Ly = textMiddle.Y;
        }

        private void AddEntity(EntityTarget target, CoreEntity entity, CommonHeader header)
        {
            if (header.PaperSpace && target.IsModelSpace) return;
            entity.Layer = ResolveName(_layers, header.LayerIndex) ?? "0";
            entity.Color = header.Color;
            entity.Linetype = header.Linetype;
            target.Entities.Add(entity);
        }

        // Helpers ------------------------------------------------------------

        private long ResolveBlockAddress(uint raw)
        {
            long address = raw & 0x00FFFFFF;
            if (((raw >> 24) & 0x40) != 0 || address < _blocksSection.Start)
                address += _blocksSection.Start;
            return address;
        }

        private long ResolveJumpAddress(uint raw)
        {
            long address = raw & 0x00FFFFFF;
            return (raw >> 24) switch
            {
                0x80 => (long)_extrasSection.Start + address,
                0x40 => (long)_blocksSection.Start + address,
                _ => address,
            };
        }

        private bool IsInSection(long position) =>
            _entitiesSection.Contains(position) || _blocksSection.Contains(position) || _extrasSection.Contains(position);

        private static string? ResolveName<T>(List<T?> entries, int index) where T : class, ITableEntryName
        {
            if (index < 0 || index >= entries.Count) return null;
            return entries[index]?.Name;
        }

        private string? ResolveBlockName(int index)
        {
            if (index < 0 || index >= _blockRecords.Count) return null;
            return _blockRecords[index]?.Name;
        }

        private static bool IsMonospaceFont(string? filename) =>
            (filename ?? "").Contains("mono", StringComparison.OrdinalIgnoreCase) ||
            (filename ?? "").Contains("consol", StringComparison.OrdinalIgnoreCase);

        private Drawing BuildDrawing()
        {
            var d = new Drawing();
            d.Transaction("DWG import", () =>
            {
                foreach (var lt in _linetypes)
                {
                    if (lt == null || lt.Name is "ByLayer" or "ByBlock") continue;
                    d.SetTable(TableKind.Linetypes, lt.Name, new Linetype
                    {
                        Name = lt.Name,
                        Description = lt.Description,
                        Pattern = (double[])lt.Pattern.Clone(),
                    });
                }
                foreach (var style in _styles)
                {
                    if (style == null) continue;
                    d.SetTable(TableKind.TextStyles, style.Name, new TextStyle
                    {
                        Name = style.Name,
                        Font = style.Font,
                        Height = style.Height,
                        WidthFactor = style.WidthFactor,
                        Oblique = style.Oblique,
                    });
                }
                foreach (var ds in _dimStyles)
                {
                    if (ds == null) continue;
                    d.SetTable(TableKind.DimStyles, ds.Name, new DimStyle
                    {
                        Name = ds.Name,
                        TextHeight = ds.TextHeight,
                        ArrowSize = ds.ArrowSize,
                        Scale = ds.Scale,
                    });
                }
                foreach (var layer in _layers)
                {
                    if (layer == null) continue;
                    var l = BkCad.Core.Layer.Default(layer.Name);
                    l.Color = layer.Color;
                    l.Linetype = layer.Linetype;
                    l.On = layer.On;
                    l.Frozen = layer.Frozen;
                    l.Locked = layer.Locked;
                    d.SetTable(TableKind.Layers, l.Name, l);
                }
                foreach (var block in _blocks)
                    d.SetBlock(block.Name, block);
                foreach (var entity in _entities)
                    d.Add(entity);

                d.UpdateHeader(h =>
                {
                    h.Ltscale = _ltscale > 0 ? _ltscale : 1;
                    h.Clayer = ResolveName(_layers, _currentLayer) ?? "0";
                    h.Ccolor = _currentColor;
                    h.Cltype = ResolveName(_linetypes, _currentLinetype)
                        ?? (_currentLinetype == short.MaxValue - 1 ? "ByBlock" : "ByLayer");
                    h.TextStyle = ResolveName(_styles, _currentTextStyle) ?? "Standard";
                    h.DimStyle = ResolveName(_dimStyles, _currentDimStyle) ?? "Standard";
                    h.TextHeight = _textHeight > 0 ? _textHeight : 2.5;
                    h.LinearFormat = _linearFormat;
                    h.LinearPrecision = Math.Max(0, _linearPrecision);
                    h.AngularFormat = _angularFormat;
                    h.AngularPrecision = Math.Max(0, _angularPrecision);
                    h.Pdmode = _pointMode;
                    h.Pdsize = _pointSize;
                });
            });
            d.ClearHistory();
            d.MarkSaved();
            return d;
        }

        // Raw stream access --------------------------------------------------

        private void Ensure(int count)
        {
            if (count < 0 || _pos < 0 || _pos + count > _data.Length)
                throw new InvalidDataException("The DWG file is damaged or incomplete.");
        }

        private byte ReadByte()
        {
            Ensure(1);
            return _data[_pos++];
        }

        private short ReadInt16()
        {
            Ensure(2);
            var value = BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(_pos));
            _pos += 2;
            return value;
        }

        private ushort ReadUInt16()
        {
            Ensure(2);
            var value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_pos));
            _pos += 2;
            return value;
        }

        private int ReadInt32()
        {
            Ensure(4);
            var value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos));
            _pos += 4;
            return value;
        }

        private uint ReadUInt32()
        {
            Ensure(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos));
            _pos += 4;
            return value;
        }

        private double ReadDouble()
        {
            Ensure(8);
            var value = BinaryPrimitives.ReadDoubleLittleEndian(_data.AsSpan(_pos));
            _pos += 8;
            return value;
        }

        private void Skip(int bytes)
        {
            Ensure(bytes);
            _pos += bytes;
        }

        private string ReadFixedText(int length)
        {
            Ensure(length);
            var text = _encoding.GetString(_data, _pos, length);
            _pos += length;
            var end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }

        private string ReadVariableText()
        {
            var length = ReadInt16();
            if (length <= 0) return "";
            Ensure(length);
            var text = _encoding.GetString(_data, _pos, length).Replace("\0", "");
            _pos += length;
            return text;
        }

        private Vec2 ReadPlanePoint(CommonHeader header)
        {
            var x = ReadDouble();
            var y = ReadDouble();
            return new Vec2(x, y);
        }

        private Vec3 ReadPlanePoint3(CommonHeader header)
        {
            var x = ReadDouble();
            var y = ReadDouble();
            return new Vec3(x, y, header.Elevation);
        }

        private Vec3 ReadPoint3D(CommonHeader header)
        {
            var x = ReadDouble();
            var y = ReadDouble();
            var z = (header.RawFlags & 0x04) != 0 ? 0 : ReadDouble();
            return new Vec3(x, y, z);
        }

        private Vec3 Read3Raw()
        {
            var x = ReadDouble();
            var y = ReadDouble();
            var z = ReadDouble();
            return new Vec3(x, y, z);
        }
    }

    private interface ITableEntryName
    {
        string Name { get; }
    }

    private sealed class LayerEntry : ITableEntryName
    {
        public string Name { get; init; } = "";
        public int Color { get; init; }
        public string Linetype { get; init; } = "Continuous";
        public bool On { get; init; }
        public bool Frozen { get; init; }
        public bool Locked { get; init; }
    }

    private sealed class LinetypeEntry : ITableEntryName
    {
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public double[] Pattern { get; init; } = [];
    }

    private sealed class StyleEntry : ITableEntryName
    {
        public string Name { get; init; } = "";
        public string Font { get; init; } = "sans";
        public double Height { get; init; }
        public double WidthFactor { get; init; } = 1;
        public double Oblique { get; init; }
        public string? SourceFont { get; init; }
        public string? SourceBigFont { get; init; }
    }

    private sealed class DimStyleEntry : ITableEntryName
    {
        public string Name { get; init; } = "";
        public double Scale { get; init; } = 1;
        public double ArrowSize { get; init; }
        public double TextHeight { get; init; } = 2.5;
    }

    private sealed record BlockRecordEntry(string Name, uint Address);

    private sealed class CommonHeader
    {
        public byte RawFlags;
        public short LayerIndex;
        public ushort Options;
        public int Color = Schema.ColorByLayer;
        public string Linetype = "ByLayer";
        public double Elevation;
        public double Thickness;
        public bool PaperSpace;
    }

    private sealed class EntityTarget
    {
        public readonly Block? Block;
        public readonly List<CoreEntity> Entities = [];
        public bool IsModelSpace => Block == null;

        public EntityTarget(Block? block) => Block = block;
    }

    private readonly record struct TableDescriptor(int ItemSize, int Count, int Seeker);

    private readonly record struct Section(int Start, int Size)
    {
        public bool Contains(long position) => position >= Start && position < (long)Start + Size;
    }

    private readonly record struct Vec2(double X, double Y);

    private readonly record struct Vec3(double X, double Y, double Z);

    private enum EntityKind : byte
    {
        LINE = 1,
        POINT = 2,
        CIRCLE = 3,
        SHAPE = 4,
        REPEAT = 5,
        ENDREP = 6,
        TEXT = 7,
        ARC = 8,
        TRACE = 9,
        LOAD = 10,
        SOLID = 11,
        BLOCK = 12,
        ENDBLK = 13,
        INSERT = 14,
        ATTDEF = 15,
        ATTRIB = 16,
        SEQEND = 17,
        JUMP = 18,
        POLYLINE = 19,
        VERTEX = 20,
        LINE3D = 21,
        FACE3D = 22,
        DIMENSION = 23,
        VIEWPORT = 24,
    }
}
