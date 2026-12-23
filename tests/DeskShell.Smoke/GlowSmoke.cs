using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell;
using DeskShell.Notch;

internal static class GlowSmoke
{
    internal static readonly string[] Modes = ["steady", "breathing", "laser", "scanner", "ripple", "aurora", "heartbeat"];

    // Opt-in desktop probe. WPF rendering callbacks measure UI cadence, not physical display presents.
    internal static void Measure(Action<bool, string> require)
    {
        var window = new NotchGlow { Width = 240, Height = 56 };
        var strip = (GlowStrip)window.Content;
        window.SetEdge(NotchShape.Edge(16, 186, 40, NotchWindow.Ear, 13));
        var style = new NotchStyle { GlowColor = "#F2590D" };
        var process = Process.GetCurrentProcess();
        Console.WriteLine($"WPF rendering tier {RenderCapability.Tier >> 16}, motion {SystemParameters.ClientAreaAnimation}");
        try
        {
            window.Show();
            foreach (var mode in Modes)
            {
                style.Breathing = mode != "steady";
                style.GlowAnimation = mode;
                window.Configure(style);
                DrawerSmoke.Pump(250);
                var pixels = Capture(strip);
                require(pixels.Any(b => b != 0), $"{mode} renders a visible edge");
                var changed = false;
                for (var i = 0; i < 6; i++)
                {
                    DrawerSmoke.Pump(180);
                    var next = Capture(strip);
                    changed |= !pixels.SequenceEqual(next);
                }
                var moving = mode != "steady" && SystemParameters.ClientAreaAnimation;
                require(changed == moving, $"{mode} motion matches preferences");
                if (!moving) continue;

                // Measure the actual idle effect before subscribing to Rendering, which itself drives work.
                var idleCpu = process.TotalProcessorTime;
                var idle = Stopwatch.StartNew();
                DrawerSmoke.Pump(1800);
                Console.WriteLine($"{mode} · without frame observer {(process.TotalProcessorTime - idleCpu).TotalMilliseconds / idle.Elapsed.TotalMilliseconds:P1} of one core");
                var times = new List<double>();
                var cpu = process.TotalProcessorTime;
                var clock = Stopwatch.StartNew();
                void Sample(object? sender, EventArgs args) => times.Add(clock.Elapsed.TotalMilliseconds);
                CompositionTarget.Rendering += Sample;
                try { DrawerSmoke.Pump(1800); }
                finally { CompositionTarget.Rendering -= Sample; }
                var busy = (process.TotalProcessorTime - cpu).TotalMilliseconds / clock.Elapsed.TotalMilliseconds;
                var intervals = times.Zip(times.Skip(1), (a, b) => b - a).Order().ToArray();
                require(intervals.Length > 0, $"{mode} WPF rendering callbacks received");
                Console.WriteLine($"{mode} · {1000 / intervals.Average():F1} callbacks/s · p95 {intervals[(int)(intervals.Length * 0.95)]:F1} ms · max {intervals[^1]:F1} ms · CPU {busy:P1} of one core");
                window.Hide();
                require(!strip.IsAnimating, $"{mode} pauses while hidden");
                window.Show();
            }
        }
        finally { window.Close(); }
    }

    static byte[] Capture(GlowStrip strip)
    {
        var frame = new RenderTargetBitmap(240, 56, 96, 96, PixelFormats.Pbgra32);
        frame.Render(strip);
        var bytes = new byte[240 * 56 * 4];
        frame.CopyPixels(bytes, 240 * 4, 0);
        return bytes;
    }
}
