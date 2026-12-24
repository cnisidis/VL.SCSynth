// The SynthDefs used by the tests. They make no sound: nothing is written to an output.
// Run: sclang make.scd <folder to write to>
(
var dir = thisProcess.argv[0];
var ping = { |action| { |dur=0.1, t_x=0| EnvGen.kr(Env.linen(0.01, dur, 0.01), doneAction: action) } };
var multi;
[1, 2, 14].do { |action| SynthDef(("ping" ++ action).asSymbol, ping.(action)).writeDefFile(dir) };
SynthDef(\held, { |freq=440, gate=1, amp=0.5| SinOsc.ar(freq) * amp * EnvGen.kr(Env.asr(0.01, 1, 0.05), gate, doneAction: 2) }).writeDefFile(dir);
SynthDef(\drone, { |freq=440| SinOsc.ar(freq) }).writeDefFile(dir);
// t_ and i_ arguments are moved to the front of the values, but not of the names; freqs is an array
SynthDef(\mixed, { |amp=0.5, freqs=#[100, 200, 300], t_trig=0.25, i_bus=7, rate=1.5| SinOsc.ar(freqs * rate) * amp * Decay.kr(t_trig) * In.ar(i_bus) }).writeDefFile(dir);
// These write their control to a control bus, to see from outside what a synth receives
SynthDef(\relay, { |value=0, out=0| Out.kr(out, value) }).writeDefFile(dir);
SynthDef(\relay2, { |values=#[0, 0], out=0| Out.kr(out, values) }).writeDefFile(dir);
SynthDef(\count, { |t_trig=0, out=0| Out.kr(out, PulseCount.kr(t_trig)) }).writeDefFile(dir);
multi = [
	SynthDef(\first, { |freq=440, amp=0.5| SinOsc.ar(freq) * amp }, variants: (low: [freq: 110], high: [freq: 880, amp: 0.1])),
	SynthDef(\second, { |freq=220| Saw.ar(freq) })
];
File.use(dir +/+ "two.scsyndef", "wb", { |f| multi.writeDef(f) });
0.exit;
)
