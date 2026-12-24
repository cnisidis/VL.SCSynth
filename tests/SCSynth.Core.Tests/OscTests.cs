using SCSynth.Osc;

namespace SCSynth.Tests;

public class OscTests
{
    static List<OscMessage> Read(ReadOnlySpan<byte> packet)
    {
        var messages = new List<OscMessage>();
        Assert.True(OscMessage.TryRead(packet, messages));
        return messages;
    }

    [Fact]
    public void WritesTheBytesOfTheOscSpecification()
    {
        var writer = new OscWriter();
        writer.Begin("/oscillator/4/frequency").Add(440f).End();
        // The example in the OSC 1.0 specification.
        byte[] expected = [.. "/oscillator/4/frequency\0,f\0\0"u8, 0x43, 0xdc, 0, 0];
        Assert.Equal(expected, writer.Written.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("abc")]
    [InlineData("abcd")]
    [InlineData("Ωμέγα")]
    public void ReadsWhatItWrites(string text)
    {
        var writer = new OscWriter();
        writer.BeginBundle();
        writer.Begin("/a").Add(-5).Add(text).Add(1.5f).End();
        writer.Begin("/b").End();
        var messages = Read(writer.Written.Span);
        Assert.Equal(["/a", "/b"], messages.Select(m => m.Address));
        Assert.Equal(-5, messages[0].Int(0));
        Assert.Equal(text, messages[0].Text(1));
        Assert.Equal(1.5, messages[0].Number(2));
        Assert.Empty(messages[1].Arguments);
    }

    [Fact]
    public void DamagedPacketsDoNotThrow()
    {
        var writer = new OscWriter();
        writer.BeginBundle();
        writer.Begin("/abc").Add(1).Add("text").Add([1, 2, 3]).End();
        var packet = writer.Written.ToArray();
        var random = new Random(1);
        var messages = new List<OscMessage>();
        for (int length = 0; length < packet.Length; length++)
            OscMessage.TryRead(packet.AsSpan(0, length), messages);
        for (int i = 0; i < 20000; i++)
        {
            var damaged = packet.ToArray();
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            OscMessage.TryRead(damaged, messages);
        }
    }

    [Fact]
    public void TimeTagCountsFrom1900()
    {
        Assert.Equal(2208988800UL << 32 | 0x80000000, OscWriter.TimeTag(DateTime.UnixEpoch.AddSeconds(0.5)));
    }
}
