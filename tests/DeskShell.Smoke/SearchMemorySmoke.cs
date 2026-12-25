using System.Diagnostics;
using System.IO;
using DeskShell.Search;

internal static class SearchMemorySmoke
{
    internal static void CheckMerges(Action<bool, string> require)
    {
        var temp = Directory.CreateTempSubdirectory("DeskShell-merge-");
        try
        {
            var file = Path.Combine(temp.FullName, "Z.idx");
            var volume = new VolumeIndex('Z');
            var names = new Dictionary<int, string>();
            void Put(int id, string name)
            {
                names[id] = name;
                volume.Upsert(id, 5, FileAttributes.Normal, name);
            }
            for (int i = 20; i < 90; i++) Put(i, $"entry-{i}");
            volume.FinishBuild();
            volume.Save(file);
            volume = VolumeIndex.Load(file, 'Z')!;
            require(volume.Name(volume.SlotOf(25)) == names[25], "A small reloaded index resolves file IDs");
            var rng = new Random(42);
            for (var pass = 0; pass < 30; pass++)
            {
                for (var i = 0; i < 1000; i++)
                {
                    int id = rng.Next(20, 7000);
                    if (rng.Next(4) == 0)
                    {
                        volume.Remove(id);
                        names.Remove(id);
                    }
                    else Put(id, $"name-{rng.Next(2000):D4}");
                }
                if (pass % 5 == 0)
                {
                    volume.Save(file);
                    volume = VolumeIndex.Load(file, 'Z')!;
                }
                volume.MergeIfDue(force: true);
                var slots = volume.Find((_, _) => true, CancellationToken.None);
                if (!slots.Select(volume.Name).SequenceEqual(names.Values.Order(StringComparer.Ordinal)) ||
                    !slots.Select(volume.Record).Order().SequenceEqual(names.Keys.Order()))
                    throw new InvalidOperationException($"Bad index merge at pass {pass}");
            }
            require(volume.PendingCount == 0, "30,000 creates, renames, deletes and reused slots preserve search order across reloads");
        }
        finally { temp.Delete(true); }
    }

    // Optional benchmark. Operate only on private copies, never the running explorer's index.
    internal static void Measure(Action<bool, string> require)
    {
        var original = FileIndex.Folder;
        var temp = Directory.CreateTempSubdirectory("DeskShell-index-");
        try
        {
            foreach (var file in Directory.EnumerateFiles(original, "*.idx"))
                File.Copy(file, Path.Combine(temp.FullName, Path.GetFileName(file)));
            FileIndex.Folder = temp.FullName;
            for (int pass = 1; pass <= 2; pass++)
            {
                var watch = Stopwatch.StartNew();
                FileIndex.Start();
                require(SpinWait.SpinUntil(() => !FileIndex.Building, TimeSpan.FromMinutes(4)), FileIndex.Status());
                var load = watch.ElapsedMilliseconds;
                watch.Restart();
                var count = CountMatches();
                var elapsed = watch.ElapsedMilliseconds;
                var memory = FileIndex.MemoryBytes();
                var before = GC.GetTotalMemory(true);
                require(count > 0, $"{FileIndex.Status()} · {load} ms load · {elapsed} ms query · {count} matches · {memory >> 20} MiB index");
                FileIndex.Stop(idle: true);
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                var after = GC.GetTotalMemory(true);
                require(FileIndex.MemoryBytes() == 0 && before - after > memory * 0.9,
                    $"Pass {pass} managed heap {before >> 20} MiB active, {after >> 20} MiB idle");
            }
        }
        finally
        {
            FileIndex.Stop();
            FileIndex.Folder = original;
            temp.Delete(true);
        }
    }

    // Exercise the real host timer without opening a search or editing the user's preferences.
    internal static void CheckIdle(Action<bool, string> require)
    {
        var original = FileIndex.Folder;
        var temp = Directory.CreateTempSubdirectory("DeskShell-idle-");
        try
        {
            foreach (var file in Directory.EnumerateFiles(original, "*.idx"))
                File.Copy(file, Path.Combine(temp.FullName, Path.GetFileName(file)));
            FileIndex.Folder = temp.FullName;
            var saved = temp.GetFiles("*.idx");
            require(saved.Length > 0, "Testing with isolated snapshots");
            saved[0].LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
            var host = new DeskShell.Files.FilesApp();
            host.Begin(new DeskShell.Files.FilesHost.Request(null, null, false, true),
                "DeskShell.Test." + Guid.NewGuid().ToString("N"));
            var clock = Stopwatch.StartNew();
            while ((!FileIndex.Running || FileIndex.Building) && clock.Elapsed.TotalSeconds < 60)
                DrawerSmoke.Pump(100);
            require(FileIndex.MemoryBytes() > 0 && !FileIndex.Building, FileIndex.Status());
            DrawerSmoke.Pump(4000);
            using var process = Process.GetCurrentProcess();
            long active = process.PrivateMemorySize64;
            Console.WriteLine($"Active index {FileIndex.MemoryBytes() >> 20} MiB, private commit {active >> 20} MiB");
            while ((FileIndex.Running || host.IndexStarting) && clock.Elapsed.TotalSeconds < 110)
                DrawerSmoke.Pump(200);
            process.Refresh();
            var idle = process.PrivateMemorySize64;
            require(!FileIndex.Running && FileIndex.MemoryBytes() == 0 && idle < active && saved.All(f => File.Exists(f.FullName)),
                $"Index released after {clock.Elapsed.TotalSeconds:F1} s, private commit {idle >> 20} MiB, snapshots preserved");
            host.Shutdown();
        }
        finally
        {
            FileIndex.Stop();
            FileIndex.Folder = original;
            temp.Delete(true);
        }
    }

    static int CountMatches() => FileIndex.Search(new SearchQuery("*.dll", SearchKind.Files), CancellationToken.None).Count;
}
