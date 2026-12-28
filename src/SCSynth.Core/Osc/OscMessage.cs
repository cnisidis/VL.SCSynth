using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SCSynth.Osc;

/// <summary>A received OSC message.</summary>
/// <param name="Address">Its address, such as "/n_end".</param>
/// <param name="Arguments">Its arguments: int, long, float, double, string or byte[].</param>
public sealed record OscMessage(string Address, IReadOnlyList<object> Arguments)
{
    /// <summary>The argument at an index as an integer; 0 if it is missing or no number.</summary>
    public int Int(int index) => Number(index) is var n && n is >= int.MinValue and <= int.MaxValue ? (int)n : 0;

    /// <summary>The argument at an index as a number; 0 if it is missing or no number.</summary>
    public double Number(int index) => index < Arguments.Count
        ? Arguments[index] switch { int i => i, float f => f, double d => d, long l => l, _ => 0 }
        : 0;

    /// <summary>The argument at an index as a string; empty if it is missing.</summary>
    public string Text(int index) =>
        index < Arguments.Count ? Convert.ToString(Arguments[index], CultureInfo.InvariantCulture) ?? "" : "";

    /// <inheritdoc/>
    public override string ToString() => Address + string.Concat(Enumerable.Range(0, Arguments.Count).Select(i => " " + Text(i)));

    /// <summary>Reads a packet and adds its messages to a list, those inside bundles too.</summary>
    /// <returns>False if the packet is not valid OSC. Messages before the error are kept.</returns>
    public static bool TryRead(ReadOnlySpan<byte> packet, List<OscMessage> messages)
    {
        if (packet.StartsWith("#bundle\0"u8))
        {
            if (packet.Length < 16)
                return false;
            packet = packet[16..];
            while (packet.Length >= 4)
            {
                var size = BinaryPrimitives.ReadInt32BigEndian(packet);
                if (size < 0 || size > packet.Length - 4 || !TryRead(packet.Slice(4, size), messages))
                    return false;
                packet = packet[(4 + size)..];
            }
            return packet.IsEmpty;
        }

        if (!TryReadString(ref packet, out var address) || !address.StartsWith('/'))
            return false;
        if (packet.IsEmpty)
        {
            messages.Add(new(address, []));
            return true;
        }
        if (!TryReadString(ref packet, out var tags) || !tags.StartsWith(','))
            return false;

        var arguments = new List<object>(tags.Length - 1);
        foreach (var tag in tags.AsSpan(1))
        {
            switch (tag)
            {
                case 'i' when packet.Length >= 4:
                    arguments.Add(BinaryPrimitives.ReadInt32BigEndian(packet));
                    packet = packet[4..];
                    break;
                case 'f' when packet.Length >= 4:
                    arguments.Add(BinaryPrimitives.ReadSingleBigEndian(packet));
                    packet = packet[4..];
                    break;
                case 'd' when packet.Length >= 8:
                    arguments.Add(BinaryPrimitives.ReadDoubleBigEndian(packet));
                    packet = packet[8..];
                    break;
                case 'h' or 't' when packet.Length >= 8:
                    arguments.Add(BinaryPrimitives.ReadInt64BigEndian(packet));
                    packet = packet[8..];
                    break;
                case 's' when TryReadString(ref packet, out var text):
                    arguments.Add(text);
                    break;
                case 'b' when packet.Length >= 4:
                    var size = BinaryPrimitives.ReadInt32BigEndian(packet);
                    if (size < 0 || size > packet.Length - 4)
                        return false;
                    arguments.Add(packet.Slice(4, size).ToArray());
                    packet = packet[Math.Min(packet.Length, 4 + ((size + 3) & ~3))..];
                    break;
                default:
                    return false;
            }
        }
        messages.Add(new(address, arguments));
        return true;
    }

    static bool TryReadString(ref ReadOnlySpan<byte> packet, out string text)
    {
        var end = packet.IndexOf((byte)0);
        text = end < 0 ? "" : Encoding.UTF8.GetString(packet[..end]);
        if (end < 0)
            return false;
        packet = packet[Math.Min(packet.Length, (end + 4) & ~3)..];
        return true;
    }
}
