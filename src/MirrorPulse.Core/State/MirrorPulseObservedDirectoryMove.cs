using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MirrorPulse.Core.State;

// This receipt identifies an existing feed entry. It never authorizes a native rename.
internal sealed record MirrorPulseObservedDirectoryMove(Guid OperationId, long Sequence, string PayloadSha256)
{
    private const int Size = 16 + 8 + SHA256.HashSizeInBytes;
    private const int EncodedSize = (Size + 2) / 3 * 4;

    internal string Encode()
    {
        if (OperationId == Guid.Empty || Sequence <= 0 || PayloadSha256 is not { Length: SHA256.HashSizeInBytes * 2 } ||
            PayloadSha256.Any(c => !char.IsAsciiHexDigitUpper(c)))
            throw new InvalidDataException("The journal receipt requires an operation, sequence and canonical SHA-256 digest.");
        var bytes = new byte[Size];
        OperationId.TryWriteBytes(bytes);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), Sequence);
        Convert.FromHexString(PayloadSha256).CopyTo(bytes, 24);
        return Convert.ToBase64String(bytes);
    }

    internal Guid PositionId => new(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
        "journal-directory-position/" + Encode())).AsSpan(0, 16));

    internal static MirrorPulseObservedDirectoryMove Read(MirrorPulseNamespaceMemberMoveIntent intent)
    {
        Span<byte> bytes = stackalloc byte[Size];
        if (intent.Version != 4 || intent.DirectoryMoveEvidence is not { Length: EncodedSize } evidence ||
            !Convert.TryFromBase64String(evidence, bytes, out int written) || written != Size)
            throw new InvalidDataException("An observed directory move requires its original journal receipt.");
        var value = new MirrorPulseObservedDirectoryMove(new Guid(bytes[..16]),
            BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]), Convert.ToHexString(bytes[24..]));
        if (value.OperationId == Guid.Empty || value.Sequence <= 0 || value.PositionId != intent.OperationId ||
            value.Encode() != evidence || intent.RemoteEntry is not null)
            throw new InvalidDataException("The observed directory position lost its exact journal entry.");
        return value;
    }
}
