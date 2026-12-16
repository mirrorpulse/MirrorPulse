using System.Buffers.Binary;
using System.Text;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Transport;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class LengthPrefixedFrameReaderTests
{
    [TestMethod]
    public async Task ReaderHandlesFragmentedPrefixAndPayload()
    {
        const string expected = "worker-ready";
        var payload = Encoding.UTF8.GetBytes(expected);
        var frame = new byte[ControlFrameLimits.LengthPrefixBytes + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)payload.Length);
        payload.CopyTo(frame.AsSpan(ControlFrameLimits.LengthPrefixBytes));

        await using var stream = new FragmentedReadStream(frame, 1);
        var actual = await LengthPrefixedFrameReader.ReadAsync(stream);

        Assert.AreEqual(expected, Encoding.UTF8.GetString(actual));
    }

    [TestMethod]
    public async Task ReaderReturnsEmptyPayload()
    {
        await using var stream = new MemoryStream(new byte[ControlFrameLimits.LengthPrefixBytes]);
        var actual = await LengthPrefixedFrameReader.ReadAsync(stream);

        Assert.HasCount(0, actual);
    }

    [TestMethod]
    public async Task ReaderReportsTruncatedFrame()
    {
        var frame = new byte[ControlFrameLimits.LengthPrefixBytes + 2];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, 3);
        await using var stream = new MemoryStream(frame);

        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => LengthPrefixedFrameReader.ReadAsync(stream).AsTask());
    }

    [TestMethod]
    public async Task SeededFrameBoundariesRespectReaderBudgetsAndLeaveFollowingFramesIntact()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var random = new Random(164);
        for (int i = 0; i < 128; i++)
        {
            int size = random.Next(1, 8193);
            byte[] frame = new byte[size + 2 * ControlFrameLimits.LengthPrefixBytes];
            BinaryPrimitives.WriteInt32LittleEndian(frame, size);
            random.NextBytes(frame.AsSpan(4, size));
            using var stream = new FragmentedReadStream(frame, random.Next(1, 257));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                LengthPrefixedFrameReader.ReadAsync(stream, size - 1, deadline.Token).AsTask());
            Assert.AreEqual(4L, stream.Position);
            stream.Position = 0;
            var read = await LengthPrefixedFrameReader.ReadAsync(stream, size, deadline.Token);
            CollectionAssert.AreEqual(frame.AsSpan(4, size).ToArray(), read);
            Assert.IsEmpty(await LengthPrefixedFrameReader.ReadAsync(stream, deadline.Token));
            Assert.AreEqual(stream.Length, stream.Position);
        }

        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix, ControlFrameLimits.MaxPayloadBytes + 1);
        using var oversized = new MemoryStream(prefix);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            LengthPrefixedFrameReader.ReadAsync(oversized, deadline.Token).AsTask());
    }

    private sealed class FragmentedReadStream(byte[] data, int maximumRead) : MemoryStream(data)
    {
        private readonly int _maximumRead = maximumRead;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bounded = buffer[..Math.Min(buffer.Length, _maximumRead)];
            return base.ReadAsync(bounded, cancellationToken);
        }
    }
}
