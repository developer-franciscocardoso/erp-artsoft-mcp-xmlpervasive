using System.Buffers.Binary;
using System.Text;

namespace ServiceQueryEngine;

public static class ReadWire
{
    public static async Task Send<T>(Stream stream, T message,
        CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes(ReadJson.Write(message));
        ReadJson.Require(body.Length <= ReadJson.MaxBytes, "frame_limit");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    public static async Task<T> Receive<T>(Stream stream,
        CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        ReadJson.Require(length is > 0 and <= ReadJson.MaxBytes, "frame_limit");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return ReadJson.Parse<T>(new UTF8Encoding(false, true).GetString(body));
    }
}
