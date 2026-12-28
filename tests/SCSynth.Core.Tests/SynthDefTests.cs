using SCSynth.SynthDefs;

namespace SCSynth.Tests;

public class SynthDefTests
{
    internal static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "SynthDefs", name + ".scsyndef");

    public static TheoryData<string> Files => new(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "SynthDefs"), "*.scsyndef").Select(f => Path.GetFileNameWithoutExtension(f)));

    [Theory, MemberData(nameof(Files))]
    public void WritesTheSameBytesAsSclang(string name) =>
        Assert.Equal(File.ReadAllBytes(PathOf(name)), SynthDefFile.Write([.. SynthDefFile.Load(PathOf(name))]));

    [Fact]
    public void ReadsTheDefaultsOfMovedAndArrayControls()
    {
        var def = Assert.Single(SynthDefFile.Load(PathOf("mixed")));
        Assert.Equal(["amp", "freqs", "t_trig", "i_bus", "rate"], def.Controls.Select(c => c.Name));
        Assert.Equal([0.5f], def.FindControl("amp")!.Defaults);
        Assert.Equal([100f, 200, 300], def.FindControl("freqs")!.Defaults);
        Assert.Equal([0.25f], def.FindControl("t_trig")!.Defaults);
        Assert.Equal([7f], def.FindControl("i_bus")!.Defaults);
        Assert.Equal([1.5f], def.FindControl("rate")!.Defaults);
        Assert.Equal(ControlKind.Trigger, def.FindControl("t_trig")!.Kind);
        Assert.Equal(ControlKind.Initial, def.FindControl("i_bus")!.Kind);
        Assert.Equal(ControlKind.Value, def.FindControl("rate")!.Kind);
        Assert.Null(def.FindControl("nothing"));
    }

    [Fact]
    public void ReadsSeveralDefsAndVariants()
    {
        var defs = SynthDefFile.Load(PathOf("two"));
        Assert.Equal(["first", "second"], defs.Select(d => d.Name));
        Assert.Equal(["first.low", "first.high"], defs[0].Variants.Select(v => v.Name).OrderByDescending(n => n));
    }

    [Fact]
    public void DamagedFilesThrowInvalidData()
    {
        var bytes = File.ReadAllBytes(PathOf("mixed"));
        for (int length = 0; length < bytes.Length; length++)
            Assert.ThrowsAny<InvalidDataException>(() => SynthDefFile.Read(bytes.AsSpan(0, length).ToArray()));
    }
}
