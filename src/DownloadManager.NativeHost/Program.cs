using DownloadManager.Core.Ipc;
using DownloadManager.NativeHost;

// Native Messaging host. Protocol: stdin/stdout, 4-byte little-endian length + UTF-8 JSON.
// IMPORTANT: stdout carries protocol frames only - never write anything else to it.

using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();
var processor = new HostMessageProcessor(new AppForwarder());

while (true)
{
    byte[]? message;
    try
    {
        message = await IpcFraming.ReadFrameAsync(stdin, IpcProtocol.MaxMessageBytes, CancellationToken.None);
    }
    catch (InvalidDataException ex)
    {
        // Oversized or empty frame: answer once, then exit (the stream cannot be resynchronised).
        await IpcFraming.WriteFrameAsync(stdout, IpcResponse.Fail(null, "message_too_large", ex.Message).ToBytes(), CancellationToken.None);
        return 2;
    }
    catch (EndOfStreamException)
    {
        return 0;
    }

    if (message is null) return 0; // browser closed the pipe

    byte[] reply;
    try
    {
        reply = await processor.ProcessAsync(message);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Vexrin.NativeHost: {ex.GetType().Name}");
        reply = IpcResponse.Fail(null, "internal_error", "The host failed to process the message.").ToBytes();
    }

    await IpcFraming.WriteFrameAsync(stdout, reply, CancellationToken.None);
}
