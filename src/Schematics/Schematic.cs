using System.Collections.ObjectModel;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ArcanumLib.Schematics;

/// <summary>Immutable absolute world coordinate, including the dimension.</summary>
public readonly record struct SitePosition(int X, int Y, int Z, int Dimension)
{
    public SitePosition(BlockPos pos) : this(pos.X, pos.Y, pos.Z, pos.dimension) { }
    public BlockPos ToBlockPos() => new(X, Y, Z, Dimension);
    public SitePosition At(int x, int y, int z) => new(checked(X + x), checked(Y + y), checked(Z + z), Dimension);
}

public readonly record struct SchematicSize(int Width, int Height, int Depth)
{
    public const int MaxSide = 256, MaxVolume = 262144;

    public int Volume
    {
        get
        {
            if (Width is < 1 or > MaxSide || Height is < 1 or > MaxSide || Depth is < 1 or > MaxSide
                || Width * Height * Depth > MaxVolume)
                throw new ArgumentOutOfRangeException(nameof(SchematicSize));
            return Width * Height * Depth;
        }
    }

    internal int Index(SchematicCell cell)
    {
        if ((uint)cell.X >= Width || (uint)cell.Y >= Height || (uint)cell.Z >= Depth)
            throw new ArgumentException("Cell outside schematic.", nameof(cell));
        return (cell.Y * Depth + cell.Z) * Width + cell.X;
    }

    internal SchematicCell Cell(int i, string code) => new(i % Width, i / Width / Depth, i / Width % Depth, code);
}

public readonly record struct SchematicCell(int X, int Y, int Z, string Code)
{
    public SitePosition At(SitePosition origin) => origin.At(X, Y, Z);
}

/// <summary>Mirror local X first, then rotate clockwise in quarter turns as viewed from above.</summary>
public readonly record struct SchematicTransform(int QuarterTurns, bool MirrorX = false)
{
    public int Turns => QuarterTurns & 3;

    public string ResolveVariant(IWorldAccessor world, string code)
    {
        Block Resolve(AssetLocation loc) => loc != null && world.GetBlock(loc) is { IsMissing: false, Id: > 0 } b
            ? b : throw new InvalidOperationException($"Missing block variant for {code}.");
        var block = Resolve(new AssetLocation(code));
        if (MirrorX) block = Resolve(block.GetHorizontallyFlippedBlockCode(EnumAxis.X));
        if (Turns != 0) block = Resolve(block.GetRotatedBlockCode(Turns * 90));
        return block.Code.ToString();
    }
}

/// <summary>Canonical sparse solid layer. Omitted cells never erase the destination.</summary>
public sealed class Schematic
{
    public const int MaxVariants = 4096;
    public SchematicSize Size { get; }
    public ReadOnlyCollection<SchematicCell> Cells { get; }

    public Schematic(SchematicSize size, IEnumerable<SchematicCell> cells)
    {
        Size = size;
        var used = new bool[size.Volume];
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<SchematicCell>();
        foreach (var cell in cells)
        {
            int i = size.Index(cell);
            if (used[i]) throw new ArgumentException("Duplicate cell.", nameof(cells));
            used[i] = true;
            CheckCode(cell.Code);
            if (codes.Add(cell.Code) && codes.Count > MaxVariants)
                throw new ArgumentException("Too many block variants.", nameof(cells));
            entries.Add(cell);
        }
        entries.Sort((a, b) => size.Index(a).CompareTo(size.Index(b)));
        Cells = entries.AsReadOnly();
    }

    internal static void CheckCode(string code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 192 || code == "game:air"
            || code.IndexOf(':') <= 0 || code.EndsWith(':') || code.LastIndexOf(':') != code.IndexOf(':')
            || code.Contains("..") || code.Contains(":/") || code.EndsWith('/')
            || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or ':' or '/' or '.')))
            throw new ArgumentException("Expected a qualified block or material code.", nameof(code));
    }

    /// <summary>Supply a domain resolver for directional blocks. Without one, only coordinates change.</summary>
    public Schematic Transform(SchematicTransform transform, System.Func<string, SchematicTransform, string>? variant = null)
    {
        int w = Size.Width, d = Size.Depth;
        var size = transform.Turns % 2 == 0 ? Size : new SchematicSize(d, Size.Height, w);
        var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
        return new Schematic(size, Cells.Select(c =>
        {
            int x = transform.MirrorX ? w - 1 - c.X : c.X;
            var (nx, nz) = transform.Turns switch
            {
                1 => (d - 1 - c.Z, x),
                2 => (w - 1 - x, d - 1 - c.Z),
                3 => (c.Z, w - 1 - x),
                _ => (x, c.Z)
            };
            if (!mapped.TryGetValue(c.Code, out string? code))
                mapped[c.Code] = code = variant == null ? c.Code : variant(c.Code, transform);
            return new SchematicCell(nx, c.Y, nz, code);
        }));
    }
}
