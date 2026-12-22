using System.Text;
using Vintagestory.API.Datastructures;

namespace ArcanumLib.Schematics;

/// <summary>Bounded versioned binary format. Stores qualified codes, never runtime IDs or entity data.</summary>
public static class SchematicCodec
{
    private const int Magic = 0x01435341; // ASC, version 1
    public const int MaxBytes = 24 + Schematic.MaxVariants * 193 + SchematicSize.MaxVolume * 6;

    public static byte[] Encode(Schematic schematic)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(Magic);
        var size = schematic.Size;
        writer.Write(size.Width);
        writer.Write(size.Height);
        writer.Write(size.Depth);
        var palette = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var cell in schematic.Cells) palette.TryAdd(cell.Code, (ushort)palette.Count);
        writer.Write(palette.Count);
        foreach (string code in palette.Keys)
        {
            writer.Write((byte)code.Length);
            writer.Write(Encoding.ASCII.GetBytes(code));
        }
        writer.Write(schematic.Cells.Count);
        foreach (var cell in schematic.Cells)
        {
            writer.Write(size.Index(cell));
            writer.Write(palette[cell.Code]);
        }
        return buffer.ToArray();
    }

    public static Schematic Decode(byte[] bytes)
    {
        if (bytes == null || bytes.Length is < 24 or > MaxBytes) throw new InvalidDataException("Bad schematic size.");
        using var buffer = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(buffer);
        try
        {
            if (reader.ReadInt32() != Magic) throw new InvalidDataException("Unknown schematic format.");
            var size = new SchematicSize(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            int volume = size.Volume;
            int variants = reader.ReadInt32();
            if (variants < 0 || variants > Math.Min(volume, Schematic.MaxVariants)) throw new InvalidDataException("Invalid palette size.");
            var palette = new string[variants];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < variants; i++)
            {
                int length = reader.ReadByte();
                string code = Encoding.ASCII.GetString(reader.ReadBytes(length));
                Schematic.CheckCode(code);
                if (!seen.Add(code)) throw new InvalidDataException("Duplicate variant.");
                palette[i] = code;
            }
            int count = reader.ReadInt32();
            if (count < variants || count > volume || buffer.Length - buffer.Position != 6L * count)
                throw new InvalidDataException("Invalid cell count.");
            var cells = new SchematicCell[count];
            int previous = -1, nextVariant = 0;
            for (int i = 0; i < count; i++)
            {
                int index = reader.ReadInt32(), variant = reader.ReadUInt16();
                if (index <= previous || index >= volume || variant >= variants || variant > nextVariant)
                    throw new InvalidDataException("Invalid cell.");
                if (variant == nextVariant) nextVariant++;
                previous = index;
                cells[i] = size.Cell(index, palette[variant]);
            }
            if (nextVariant != variants) throw new InvalidDataException("Unused variant.");
            return new Schematic(size, cells);
        }
        catch (Exception e) when (e is EndOfStreamException or ArgumentException)
        {
            throw new InvalidDataException("Malformed schematic.", e);
        }
    }

    public static void Save(ITreeAttribute tree, string key, Schematic schematic) => tree.SetBytes(key, Encode(schematic));
    public static Schematic? Load(ITreeAttribute tree, string key)
        => tree.GetBytes(key) is { } bytes ? Decode(bytes) : null;
}
