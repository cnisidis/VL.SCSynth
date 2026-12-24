using SCSynth;
using SCSynth.Trees;
using SCSynth.Vvvv.Factory;
using VL.Core;
using VL.Core.CompilerServices;
using VL.Core.Import;

[assembly: AssemblyInitializer(typeof(SCSynth.Vvvv.Setup.Initialization))]
[assembly: ImportAsIs(Namespace = "SCSynth.Vvvv.Nodes", Category = "SCSynth")]
// What the links between the nodes carry.
[assembly: ImportType(typeof(Server), Category = "SCSynth")]
[assembly: ImportType(typeof(TreeItem), Category = "SCSynth")]
[assembly: ImportType(typeof(AudioBus), Category = "SCSynth")]
[assembly: ImportType(typeof(ControlBus), Category = "SCSynth")]
[assembly: ImportType(typeof(SampleBuffer), Category = "SCSynth")]

// Not in the imported namespace, so that it does not become a node.
namespace SCSynth.Vvvv.Setup;

/// <summary>Registers the nodes for SynthDefs when vvvv loads this library.</summary>
public sealed class Initialization : AssemblyInitializer<Initialization>
{
    /// <inheritdoc/>
    public override void Configure(AppHost appHost)
    {
        appHost.RegisterNodeFactory("SCSynth.VL.SynthDefs", SynthDefNodeFactory.Create);
        base.Configure(appHost);
    }
}
