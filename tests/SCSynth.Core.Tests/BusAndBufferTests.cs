using SCSynth.Nodes;

namespace SCSynth.Tests;

public class BusAndBufferTests(ServerFixture fixture)
{
    readonly Server _server = fixture.Server;

    [Fact]
    public void BusesDoNotOverlapAndAreUsedAgain()
    {
        var a = _server.AllocateAudioBus(2);
        var b = _server.AllocateAudioBus(3);
        var c = _server.AllocateAudioBus();
        Assert.Equal(0, _server.Outputs.Index);
        Assert.Equal(_server.Outputs.Channels, _server.Inputs.Index);
        Assert.Equal(_server.Inputs.Index + _server.Inputs.Channels, a.Index);
        Assert.Equal([a.Index + 2, a.Index + 5], [b.Index, c.Index]);
        b.Free();
        b.Free(); // the second time does nothing
        var d = _server.AllocateAudioBus(4); // does not fit into the gap
        var e = _server.AllocateAudioBus(3);
        Assert.Equal(c.Index + 1, d.Index);
        Assert.Equal(b.Index, e.Index);
        foreach (var bus in new[] { a, c, d, e })
            bus.Free();
        Assert.Throws<ScException>(() => _server.AllocateAudioBus(1000));
    }

    [Fact]
    public async Task ControlBusesKeepWhatTheyAreSetTo()
    {
        var bus = _server.AllocateControlBus(3);
        bus.Set([1, 2, 3]);
        bus.Set(5, 1);
        Assert.Equal(new float[] { 1f, 5, 3 }, await bus.GetAsync());
        Assert.Throws<ArgumentOutOfRangeException>(() => bus.Set(0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => bus.Set([1, 2, 3, 4]));
        bus.Free();
    }

    [Fact]
    public async Task AControlFollowsABusUntilItIsUnmapped()
    {
        var from = _server.AllocateControlBus(2);
        var to = _server.AllocateControlBus(2);
        from.Set([10, 20]);
        var synth = _server.Root.AddSynth(fixture.Defs["relay2"], ("out", to));
        synth.Map("values", from); // before the server has confirmed the synth
        await Becomes(to, [10, 20]);
        from.Set([11, 21]);
        await Becomes(to, [11, 21]);
        synth.Unmap("values", 2);
        synth.Set("values", [1, 2]);
        await Becomes(to, [1, 2]);
        synth.Free();
        from.Free();
        to.Free();
    }

    internal static async Task Becomes(ControlBus bus, float[] values)
    {
        for (int i = 0; i < 100 && !values.SequenceEqual(await bus.GetAsync()); i++)
            await Task.Delay(10);
        Assert.Equal(values, await bus.GetAsync());
    }

    [Fact]
    public async Task SamplesSurviveTheWayThroughAFile()
    {
        var random = new Random(1);
        var samples = Enumerable.Range(0, 20000).Select(_ => random.NextSingle() * 2 - 1).ToArray();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var made = await _server.Buffers.FromSamplesAsync(samples, 2);
            Assert.Equal((10000, 2), (made.Frames, made.Channels));
            Assert.Equal(samples, await made.GetAsync());
            await made.WriteAsync(path);
            var read = await _server.Buffers.ReadAsync(path);
            Assert.NotEqual(made.Number, read.Number);
            Assert.Equal(made.SampleRate, read.SampleRate, 1.0);
            Assert.Equal(samples, await read.GetAsync());
            var part = await _server.Buffers.ReadAsync(path, 100, 50);
            Assert.Equal(samples[200..300], await part.GetAsync());

            await read.SetAsync(new float[] { 7, 8 }, 19998);
            Assert.Equal(new float[] { 7f, 8 }, await read.GetAsync(19998));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => read.SetAsync(new float[] { 7, 8 }, 19999));
            await read.ClearAsync();
            Assert.Equal(new float[] { 0f, 0 }, await read.GetAsync(19998));
            foreach (var buffer in new[] { made, read, part })
                buffer.Free();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => made.GetAsync());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AFileThatIsMissingOnlyFailsItself()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        var made = await _server.Buffers.AllocateAsync(1000);
        await made.WriteAsync(path);
        var tasks = Enumerable.Range(0, 10).Select(i => _server.Buffers.ReadAsync(i == 5 ? "/no/such/file.wav" : path)).ToArray();
        await Task.WhenAll(tasks).ContinueWith(_ => { });
        Assert.Equal([5], Enumerable.Range(0, 10).Where(i => tasks[i].IsFaulted));
        var e = await Assert.ThrowsAsync<ScException>(() => tasks[5]);
        Assert.Contains("could not be opened", e.Message);
        foreach (var task in tasks.Where(t => t.IsCompletedSuccessfully))
            (await task).Free();
        made.Free();
        File.Delete(path);
    }
}
