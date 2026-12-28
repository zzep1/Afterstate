using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Afterstate.Core;

namespace Afterstate;

// Chrome/Edge start a short-lived copy of the same exe for one message.
// The editor listens only while its tab picker is open. No URLs are put on
// the command line, in a temporary file or into the clipboard.
internal static class TabBridge
{
    internal static string PipeName => PipeFor(Environment.ProcessPath!);

    internal static string PipeFor(string executable)
    {
        // A stale registration from another portable copy must never feed this editor.
        string full = Path.GetFullPath(executable).ToUpperInvariant();
        string install = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..24];
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"Afterstate.Tabs.v1.{user.User!.Value}.{process.SessionId}.{install}";
    }

    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private static byte[] Reply(int count, string? error = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new { ok = error == null, count, error });

    private static async Task<byte[]> ReadAsync(Stream input, int limit, CancellationToken token)
    {
        byte[] prefix = new byte[4];
        await input.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (size <= 0 || size > limit) throw new InvalidDataException("Проверьте размер списка вкладок.");
        byte[] body = new byte[size];
        await input.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return body;
    }

    internal static async Task WriteAsync(Stream output, byte[] bytes, CancellationToken token)
    {
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        await output.WriteAsync(prefix, token).ConfigureAwait(false);
        await output.WriteAsync(bytes, token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }

    private static bool Disconnected(Exception ex) => ex is IOException or OperationCanceledException or
        TimeoutException or UnauthorizedAccessException or InvalidDataException;

    internal static async Task<int> ForwardAsync(string origin, Stream input, Stream output, string pipe)
    {
        if (origin != BrowserSetup.Origin) return 1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        byte[] answer;
        try
        {
            var bytes = await ReadAsync(input, BrowserTabs.MaxBytes, timeout.Token).ConfigureAwait(false);
            if (BrowserTabs.FromMessage(bytes).Items.Length == 0) throw new InvalidDataException();
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, Options);
            await client.ConnectAsync(1200, timeout.Token).ConfigureAwait(false);
            await WriteAsync(client, bytes, timeout.Token).ConfigureAwait(false);
            answer = await ReadAsync(client, 2048, timeout.Token).ConfigureAwait(false);
        }
        catch (InvalidDataException) { answer = Reply(0, "Проверьте список вкладок и обновите расширение."); }
        catch (Exception ex) when (Disconnected(ex)) { answer = Reply(0, "Откройте «Вкладки» в Afterstate и повторите передачу."); }

        try
        {
            await WriteAsync(output, answer, timeout.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (Disconnected(ex)) { return 1; }
    }

    internal static async Task ListenAsync(string pipe, Func<TabSelection, Task<int>> receive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
            try
            {
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var bytes = await ReadAsync(server, BrowserTabs.MaxBytes, timeout.Token).ConfigureAwait(false);
                var selection = BrowserTabs.FromMessage(bytes);
                timeout.Token.ThrowIfCancellationRequested();
                int count = await receive(selection).ConfigureAwait(false);
                byte[] response = count > 0 ? Reply(count) : Reply(0, "Эти страницы уже добавлены или окно импорта закрыто.");
                await WriteAsync(server, response, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (Disconnected(ex))
            {
                if (stop.IsCancellationRequested) return;
                // The user can retry after closing the popup or sending a malformed frame.
            }
        }
    }
}
