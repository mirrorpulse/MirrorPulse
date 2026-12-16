using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MirrorPulse.Acceptance;

public static class InstalledMediaReads
{
    public sealed record Observation(string Name, long Bytes, string Sha256, int Ranges,
        long FirstRangeMs, long ElapsedMs, long StartMs, long FinishMs, bool Thumbnail)
    {
        public double MiBPerSecond => Bytes * 1000.0 / (1024 * 1024 * Math.Max(1, ElapsedMs));
    }

    private static Observation Read(string name, string directory, byte[] expected, Stopwatch clock)
    {
        string path = Path.Combine(directory, name);
        long start = clock.ElapsedMilliseconds;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1, FileOptions.RandomAccess);
        if (input.Length != expected.Length) throw new InvalidDataException($"Length changed for {name}.");
        var random = new Random(154);
        byte[] buffer = new byte[4096];
        long first = -1;
        const int samples = 20;
        for (int i = 0; i < samples; i++)
        {
            int offset = i switch
            {
                0 => expected.Length - 127,
                1 => 0,
                2 => expected.Length / 2 - 23,
                3 => Math.Min(65521, expected.Length - 1),
                _ => random.Next(expected.Length)
            };
            int size = Math.Min(buffer.Length, expected.Length - offset);
            input.Position = offset;
            input.ReadExactly(buffer, 0, size);
            if (!expected.AsSpan(offset, size).SequenceEqual(buffer.AsSpan(0, size)))
                throw new InvalidDataException($"Range mismatch for {name} at {offset}.");
            if (i == 0) first = clock.ElapsedMilliseconds - start;
        }

        bool thumbnail = name is "photo.jpg" or "diagram.png";
        if (thumbnail)
        {
            input.Position = 0;
            using var image = Image.FromStream(input);
            using var preview = image.GetThumbnailImage(96, 64, null, IntPtr.Zero);
            if (image.Width != 768 || image.Height != 512 || preview.Width != 96 || preview.Height != 64)
                throw new InvalidDataException($"Thumbnail mismatch for {name}.");
        }

        input.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(input));
        if (hash != Convert.ToHexString(SHA256.HashData(expected)))
            throw new InvalidDataException($"Full content mismatch for {name}.");
        long finish = clock.ElapsedMilliseconds;
        return new(name, expected.Length, hash, samples, first, finish - start, start, finish, thumbnail);
    }

    public static Observation[] Check(string source, string directory, string[] names)
    {
        if (names.Length != 5 || names.Distinct().Count() != names.Length || names.Any(n => n != Path.GetFileName(n)))
            throw new ArgumentException("Expected the five synthetic media names.");
        var expected = names.Select(name =>
        {
            string path = Path.Combine(source, name);
            if (new FileInfo(path).Length is < 256 or > 16777216) throw new InvalidDataException("Fixture size changed.");
            return File.ReadAllBytes(path);
        }).ToArray();
        using var start = new Barrier(names.Length);
        var clock = Stopwatch.StartNew();
        var tasks = names.Select((name, i) => Task.Factory.StartNew(() =>
        {
            if (!start.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Concurrent reader startup failed.");
            return Read(name, directory, expected[i], clock);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        if (!Task.WaitAll(tasks, TimeSpan.FromSeconds(120))) throw new TimeoutException("Installed media read deadline.");
        var observations = tasks.Select(task => task.Result).ToArray();
        if (observations.Skip(1).Any(item => item.FirstRangeMs > 30000))
            throw new TimeoutException("An interactive range waited over 30 seconds.");
        return observations;
    }
}
