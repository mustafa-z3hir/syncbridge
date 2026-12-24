using System.Text;

namespace SyncBridge.Host.Protocol;

public enum BinaryFrameKind : byte
{
    ScreenFrame = 0x01,
    FileDownloadChunk = 0x02,
    FileUploadChunk = 0x03,
    Thumbnail = 0x04
}

public static class BinaryFraming
{
    public const int MaxFrameSize = 2 * 1024 * 1024; // 2 MiB
    public const int FileChunkSize = 256 * 1024;     // 256 KiB

    public static bool TryParseIdPayload(ReadOnlySpan<byte> frame, out BinaryFrameKind kind, out string id, out ReadOnlySpan<byte> payload)
    {
        kind = default;
        id = "";
        payload = default;

        if (frame.Length < 2)
            return false;

        kind = (BinaryFrameKind)frame[0];
        if (kind == BinaryFrameKind.ScreenFrame)
        {
            payload = frame[1..];
            return true;
        }

        int idLen = frame[1];
        if (frame.Length < 2 + idLen)
            return false;

        id = Encoding.ASCII.GetString(frame.Slice(2, idLen));
        payload = frame[(2 + idLen)..];
        return true;
    }

    public static byte[] EncodeWithId(BinaryFrameKind kind, string id, ReadOnlySpan<byte> payload)
    {
        var idBytes = Encoding.ASCII.GetBytes(id);
        if (idBytes.Length > 255)
            throw new ArgumentException("Transfer id exceeds 255 bytes.", nameof(id));

        var total = 2 + idBytes.Length + payload.Length;
        if (total > MaxFrameSize)
            throw new ArgumentException($"Frame size {total} exceeds MaxFrameSize {MaxFrameSize}.", nameof(payload));

        var buffer = new byte[total];
        buffer[0] = (byte)kind;
        buffer[1] = (byte)idBytes.Length;
        idBytes.CopyTo(buffer.AsSpan(2));
        payload.CopyTo(buffer.AsSpan(2 + idBytes.Length));
        return buffer;
    }
}
