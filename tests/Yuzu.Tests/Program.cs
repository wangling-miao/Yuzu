using Yuzu.Core;
using Yuzu.Tests;

var models = args[0];
Console.WriteLine(NativeProcessor.Probe());
using var face = new NativeProcessor(Pipeline.Face,Backend.CPU,models);
using var body = new NativeProcessor(Pipeline.Pose,Backend.CPU,Path.Combine(models,"yolo11n-pose.onnx"));
foreach (var v in new[]{(0f,0f,0f,0f),(1f,0f,0f,0f),(1f,1f,1f,0f),(1f,0f,1f,.2f)})
{
    using var f = Synthetic.Draw(v.Item1,v.Item2,v.Item3,v.Item4);
    var a = face.Infer(f); var b = body.Infer(f);
    Console.WriteLine($"F {a.Confidence:F3} ypr={a.Yaw:F2} {a.Pitch:F2} {a.Roll:F2} blink={a.BlinkLeft:F2}/{a.BlinkRight:F2} mouth={a.Jaw:F2} smile={a.Smile:F2}");
    Console.WriteLine($"P {b.Confidence:F3} S={b.ShoulderL} E={b.ElbowL} W={b.WristL}");
}
