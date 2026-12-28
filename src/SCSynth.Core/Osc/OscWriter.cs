using System.Buffers.Binary;
using System.Text;

namespace SCSynth.Osc;

/// <summary>
/// Writes OSC messages and bundles into a buffer that is reused, so that writing does not allocate once the buffer has grown
/// to its working size. Not thread-safe.
/// </summary>
/// <example><code>writer.Begin("/n_set").Add(1000).Add("freq").Add(440f).End();</code></example>
public sealed class OscWriter
{
    /// <summary>The OSC time stamp that means "as soon as it arrives".</summary>
    public const ulong Immediately = 1;

    byte[] _data = new byte[1024];
    byte[] _arguments = new byte[256];
    byte[] _tags = new byte[64];
    int _length, _argumentLength, _tagLength;
    int _sizeAt = -1;
    bool _inBundle, _inMessage;

    /// <summary>What has been written so far. Valid until the next write.</summary>
    public ReadOnlyMemory<byte> Written => _data.AsMemory(0, _length);

    /// <summary>Number of bytes written so far.</summary>
    public int Length => _length;

    /// <summary>Forgets everything written.</summary>
    public void Clear()
    {
        _length = 0;
        _inBundle = _inMessage = false;
    }

    /// <summary>Starts a bundle: all messages that follow, until <see cref="Clear"/>, belong to it.</summary>
    public void BeginBundle(ulong timeTag = Immediately)
    {
        if (_length != 0)
            throw new InvalidOperationException("A bundle can only be started in an empty writer.");
        "#bundle\0"u8.CopyTo(Reserve(ref _data, ref _length, 8));
        BinaryPrimitives.WriteUInt64BigEndian(Reserve(ref _data, ref _length, 8), timeTag);
        _inBundle = true;
    }

    /// <summary>Starts a message. Add its arguments, then call <see cref="End"/>.</summary>
    public OscWriter Begin(string address)
    {
        if (_inMessage)
            throw new InvalidOperationException("The message before was not ended.");
        if (_length != 0 && !_inBundle)
            throw new InvalidOperationException("Several messages need a bundle.");
        _sizeAt = _length;
        if (_inBundle)
            Reserve(ref _data, ref _length, 4);
        WriteString(ref _data, ref _length, address);
        _argumentLength = _tagLength = 0;
        _inMessage = true;
        return Tag((byte)',');
    }

    /// <summary>Adds an integer.</summary>
    public OscWriter Add(int value)
    {
        BinaryPrimitives.WriteInt32BigEndian(Reserve(ref _arguments, ref _argumentLength, 4), value);
        return Tag((byte)'i');
    }

    /// <summary>Adds a float.</summary>
    public OscWriter Add(float value)
    {
        BinaryPrimitives.WriteSingleBigEndian(Reserve(ref _arguments, ref _argumentLength, 4), value);
        return Tag((byte)'f');
    }

    /// <summary>Adds a string.</summary>
    public OscWriter Add(string value)
    {
        WriteString(ref _arguments, ref _argumentLength, value);
        return Tag((byte)'s');
    }

    /// <summary>Adds a block of bytes.</summary>
    public OscWriter Add(ReadOnlySpan<byte> value)
    {
        BinaryPrimitives.WriteInt32BigEndian(Reserve(ref _arguments, ref _argumentLength, 4), value.Length);
        value.CopyTo(Reserve(ref _arguments, ref _argumentLength, Padded(value.Length)));
        return Tag((byte)'b');
    }

    /// <summary>Ends the message.</summary>
    public void End()
    {
        if (!_inMessage)
            throw new InvalidOperationException("No message was started.");
        _tags.AsSpan(0, _tagLength).CopyTo(Reserve(ref _data, ref _length, Padded(_tagLength + 1)));
        _arguments.AsSpan(0, _argumentLength).CopyTo(Reserve(ref _data, ref _length, _argumentLength));
        if (_inBundle)
            BinaryPrimitives.WriteInt32BigEndian(_data.AsSpan(_sizeAt), _length - _sizeAt - 4);
        _inMessage = false;
    }

    /// <summary>The OSC time stamp of a moment.</summary>
    public static ulong TimeTag(DateTime utc)
    {
        var ticks = (ulong)(utc - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks;
        var seconds = ticks / TimeSpan.TicksPerSecond;
        var fraction = ((ticks % TimeSpan.TicksPerSecond) << 32) / TimeSpan.TicksPerSecond;
        return seconds << 32 | fraction;
    }

    OscWriter Tag(byte tag)
    {
        if (!_inMessage)
            throw new InvalidOperationException("Call Begin before adding arguments.");
        Reserve(ref _tags, ref _tagLength, 1)[0] = tag;
        return this;
    }

    static void WriteString(ref byte[] buffer, ref int length, string value)
    {
        var count = Encoding.UTF8.GetByteCount(value);
        Encoding.UTF8.GetBytes(value, Reserve(ref buffer, ref length, Padded(count + 1)));
    }

    static int Padded(int count) => (count + 3) & ~3;

    // Returns the next bytes, cleared, and grows the buffer when needed.
    static Span<byte> Reserve(ref byte[] buffer, ref int length, int count)
    {
        if (length + count > buffer.Length)
            Array.Resize(ref buffer, Math.Max(buffer.Length * 2, length + count));
        var span = buffer.AsSpan(length, count);
        span.Clear();
        length += count;
        return span;
    }
}
