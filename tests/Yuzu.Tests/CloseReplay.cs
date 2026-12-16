using System.Diagnostics;
using Yuzu.Core;

namespace Yuzu.Tests;

// Repeated full CPU pipeline with the elbows below a 640x342 crop. Only
// synthesized pixels and monotonic times are used. No input/output images.
internal static class CloseReplay
{
    public static async Task Run(string models, int seconds)
    {
        if (seconds is < 12 or > 3600 || seconds % 12 != 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var neutral = Synthetic.Draw(height: 342);
        using var first = Synthetic.Draw(height: 342, nearHands: 1, palmOffset: 116, leftBlink: 1);
        using var both = Synthetic.Draw(height: 342, nearHands: 3, palmOffset: 116);
        using var lowered = Synthetic.Draw(height: 342, nearHands: 3, palmOffset: 127, wristY: 291);
        using var other = Synthetic.Draw(height: 342, nearHands: 2, palmOffset: 95);
        using var missing = new VideoFrame(640, 342, 0);
        missing.Bytes.AsSpan().Fill(152);
        var file = new Installed(models, Path.Combine(models, ModelStore.PoseName), Path.Combine(models, ModelStore.Palm.Files.Keys.Single()));
        var lanes = new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm}.Select(p => new InferenceLane(new NativeProcessor(p, Backend.CPU, file.PathFor(p)), p == Pipeline.Face ? 30 : 15)).ToArray();
        var results = lanes.Select(_ => new List<double>()).ToArray();
        var endToEnd = lanes.Select(_ => new List<long>()).ToArray();
        var delays = Enumerable.Range(0, 8).Select(_ => new List<long>()).ToArray();
        long[] previous = [-1, -1, -1];
        var tracker = new Smoother();
        var c = new Calibration(TrackingMode.Raise);
        Neutral? zero = null;
        var watch = Stopwatch.StartNew();
        var source = new[] { neutral, first, both, lowered, other, missing, neutral, both };
        const int dur = 1500;
        int cycle = dur * source.Length;
        int offered = 0;
        int lastHit = -1;
        long next = 0, report = 0;
        int unwanted = 0;
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            long ms = watch.ElapsedMilliseconds;
            if (ms < next) { await Task.Delay((int)Math.Max(1, next - ms)); continue; }
            long now = Environment.TickCount64;
            int phase = (int)(ms / dur) % source.Length;
            var template = source[phase];
            using var image = new VideoFrame(640, 342, now);
            Buffer.BlockCopy(template.Bytes, 0, image.Bytes, 0, image.ByteCount);
            offered++;
            next = ms + 34;
            for (int i = 0; i < 3; i++)
            {
                var lane = lanes[i]; lane.Offer(image);
                if (!lane.State.Ready) throw new InvalidOperationException(lane.State.Error);
                var latest = lane.Latest;
                if (latest != null && latest.Time > previous[i])
                {
                    results[i].Add(latest.Milliseconds);
                    endToEnd[i].Add(now - latest.Time);
                    previous[i] = latest.Time;
                }
            }
            var face = lanes[0].Latest; var pose = lanes[1].Latest; var hand = lanes[2].Latest;
            if (zero == null && phase == 0) zero = c.Add(face, pose, now);
            var r = tracker.At(now, face, pose, zero ?? new(), false, TrackingMode.Raise, hand);
            bool l = tracker.LeftRaised && r.Right.Upper > 48, rr = tracker.RightRaised && r.Left.Upper < -48;
            bool rest = Math.Abs(r.Right.Upper - 12) < .6 && Math.Abs(r.Left.Upper + 12) < .6;
            bool hit = phase switch
            {
                0 or 3 or 6 => rest && face?.Data.Seen == true && (phase == 3 || hand?.Data.Seen == false),
                1 => l && !rr && r.RightEye == 1 && r.LeftEye < .1,
                2 or 7 => l && rr,
                4 => rr && !l,
                _ => rest && face?.Data.Seen == false
            };
            if (zero != null && hit && lastHit != ms / dur) { delays[phase].Add(ms % dur); lastHit = (int)(ms / dur); }
            if (ms % dur > 840 && ((phase == 1 && rr) || (phase == 4 && l) || (phase is 0 or 3 or 5 or 6 && (l || rr)))) unwanted++;
            if (ms >= report)
            {
                Console.WriteLine($"t={ms} offered={offered} phaseHits={string.Join(',', delays.Select(x => x.Count))} unwanted={unwanted} workingSet={Environment.WorkingSet / 1048576}MiB");
                report += 60000;
            }
        }
        foreach (var lane in lanes) await lane.DisposeAsync();
        int n = 0;
        foreach (var pipeline in Enum.GetValues<Pipeline>())
        {
            var t = results[n].Order().ToArray();
            if (t.Length == 0) throw new InvalidOperationException("No completed frames: " + pipeline);
            var age = endToEnd[n].Order().ToArray(); n++;
            Console.WriteLine($"{pipeline} CPU completed={t.Length}, fps={t.Length / (double)seconds:F1}, inference median={t[t.Length / 2]:F1}ms P95={t[(int)(t.Length * .95)]:F1}ms, observed age median={age[age.Length / 2]}ms P95={age[(int)(age.Length * .95)]}ms");
        }
        string[] names = ["rest", "left wink + raise", "both", "lowered", "right", "empty", "return", "both"];
        for (int i = 0; i < delays.Length; i++)
        {
            var t = delays[i].Order().ToArray();
            if (t.Length == 0) throw new InvalidOperationException("No observations: " + names[i]);
            Console.WriteLine($"{names[i]} {t.Length}/{seconds * 1000 / cycle} median={t[t.Length / 2]}ms P95={t[(int)(t.Length * .95)]}ms");
        }
        Console.WriteLine($"duration={watch.Elapsed.TotalSeconds:F2}s offered={offered} unwanted={unwanted}");
        if (unwanted > 0 || delays.Any(t => t.Count < seconds * 1000 / cycle)) throw new InvalidOperationException("some phases missed");
        Console.WriteLine("PASS generated 640x342 cropped real-time CPU inference, independent face/pose/palm, no camera");
    }
}
