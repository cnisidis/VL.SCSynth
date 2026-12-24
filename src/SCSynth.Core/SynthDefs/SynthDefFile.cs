using System.Buffers.Binary;
using System.Text;

namespace SCSynth.SynthDefs;

/// <summary>Reads and writes compiled SynthDefs (.scsyndef, format version 2). A file can hold several.</summary>
public static class SynthDefFile
{
    const int Version = 2;

    /// <summary>Reads all SynthDefs of a file.</summary>
    /// <exception cref="InvalidDataException">It is not a SynthDef file, is cut off, or has another version.</exception>
    public static IReadOnlyList<SynthDef> Load(string path)
    {
        try
        {
            return Read(File.ReadAllBytes(path));
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    /// <summary>Reads all SynthDefs from the bytes of a file.</summary>
    /// <exception cref="InvalidDataException">It is no SynthDef file, is cut off, or has another version.</exception>
    public static IReadOnlyList<SynthDef> Read(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes);
        if (!reader.Bytes(4).SequenceEqual("SCgf"u8))
            throw new InvalidDataException("Not a SynthDef file.");
        var version = reader.Int();
        if (version != Version)
            throw new InvalidDataException($"SynthDef format version {version} is not supported, only version {Version}.");
        var defs = new SynthDef[reader.Count(reader.Short())];
        for (int i = 0; i < defs.Length; i++)
            defs[i] = ReadSynthDef(ref reader);
        return defs;
    }

    /// <summary>Writes SynthDefs as the bytes of a file, as scsynth takes them.</summary>
    public static byte[] Write(params SynthDef[] defs)
    {
        var writer = new Writer();
        writer.Bytes("SCgf"u8);
        writer.Int(Version);
        writer.Short((short)defs.Length);
        foreach (var def in defs)
            WriteSynthDef(writer, def);
        return writer.ToArray();
    }

    static SynthDef ReadSynthDef(ref Reader reader)
    {
        var name = reader.Name();
        var constants = reader.Floats(reader.Int());
        var values = reader.Floats(reader.Int());
        var names = new (string, int)[reader.Count(reader.Int())];
        for (int i = 0; i < names.Length; i++)
            names[i] = (reader.Name(), reader.Int());
        var ugens = new UGen[reader.Count(reader.Int())];
        for (int i = 0; i < ugens.Length; i++)
        {
            var ugenName = reader.Name();
            var rate = (Rate)reader.Byte();
            var inputs = new UGenInput[reader.Count(reader.Int())];
            var outputs = new Rate[reader.Count(reader.Int())];
            var special = reader.Short();
            for (int k = 0; k < inputs.Length; k++)
                inputs[k] = new(reader.Int(), reader.Int());
            for (int k = 0; k < outputs.Length; k++)
                outputs[k] = (Rate)reader.Byte();
            ugens[i] = new(ugenName, rate, special, inputs, outputs);
        }
        var variants = new Variant[reader.Count(reader.Short())];
        for (int i = 0; i < variants.Length; i++)
            variants[i] = new(reader.Name(), reader.Floats(values.Length));
        return new(name, constants, values, names, ugens, variants);
    }

    static void WriteSynthDef(Writer writer, SynthDef def)
    {
        writer.Name(def.Name);
        writer.Int(def.Constants.Count);
        writer.Floats(def.Constants);
        writer.Int(def.Values.Count);
        writer.Floats(def.Values);
        writer.Int(def.Names.Count);
        foreach (var (name, index) in def.Names)
        {
            writer.Name(name);
            writer.Int(index);
        }
        writer.Int(def.UGens.Count);
        foreach (var ugen in def.UGens)
        {
            writer.Name(ugen.Name);
            writer.Byte((byte)ugen.Rate);
            writer.Int(ugen.Inputs.Count);
            writer.Int(ugen.Outputs.Count);
            writer.Short(ugen.SpecialIndex);
            foreach (var input in ugen.Inputs)
            {
                writer.Int(input.Source);
                writer.Int(input.Index);
            }
            foreach (var output in ugen.Outputs)
                writer.Byte((byte)output);
        }
        writer.Short((short)def.Variants.Count);
        foreach (var variant in def.Variants)
        {
            if (variant.Values.Count != def.Values.Count)
                throw new ArgumentException($"Variant '{variant.Name}' needs {def.Values.Count} values.");
            writer.Name(variant.Name);
            writer.Floats(variant.Values);
        }
    }

    ref struct Reader(ReadOnlySpan<byte> rest)
    {
        ReadOnlySpan<byte> _rest = rest;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (count > _rest.Length)
                throw new InvalidDataException("The SynthDef file is cut off.");
            var bytes = _rest[..count];
            _rest = _rest[count..];
            return bytes;
        }

        // Every counted item takes at least one byte, so a damaged count is caught before it becomes a huge array.
        public readonly int Count(int count) => count >= 0 && count <= _rest.Length
            ? count
            : throw new InvalidDataException("The SynthDef file is damaged.");

        public byte Byte() => Bytes(1)[0];
        public short Short() => BinaryPrimitives.ReadInt16BigEndian(Bytes(2));
        public int Int() => BinaryPrimitives.ReadInt32BigEndian(Bytes(4));
        public string Name() => Encoding.Latin1.GetString(Bytes(Byte()));

        public float[] Floats(int count)
        {
            var floats = new float[Count(count)];
            for (int i = 0; i < floats.Length; i++)
                floats[i] = BinaryPrimitives.ReadSingleBigEndian(Bytes(4));
            return floats;
        }
    }

    sealed class Writer
    {
        readonly MemoryStream _stream = new();

        public void Bytes(ReadOnlySpan<byte> bytes) => _stream.Write(bytes);
        public void Byte(byte value) => _stream.WriteByte(value);

        public void Short(short value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(bytes, value);
            _stream.Write(bytes);
        }

        public void Int(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            _stream.Write(bytes);
        }

        public void Floats(IReadOnlyList<float> values)
        {
            foreach (var value in values)
                Int(BitConverter.SingleToInt32Bits(value));
        }

        public void Name(string name)
        {
            var bytes = Encoding.Latin1.GetBytes(name);
            if (bytes.Length > 255)
                throw new ArgumentException($"Names in a SynthDef can have 255 characters at most: '{name}'.");
            Byte((byte)bytes.Length);
            Bytes(bytes);
        }

        public byte[] ToArray() => _stream.ToArray();
    }
}
