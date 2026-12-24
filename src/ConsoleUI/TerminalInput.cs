using System.Runtime.InteropServices;
using System.Text;
using XenoAtom.Terminal;
using XenoAtom.Terminal.Backends;

namespace Litectl.ConsoleUI;

// XenoAtom 2.7 drops CSI 12~/13~/14~ before raising key events. Feed its
// public VT decoder the equivalent SS3 sequences, leaving pasted text alone.
internal sealed class TerminalInput : IAsyncDisposable
{
    private readonly VirtualTerminalBackend decoder = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task reader;
    private string pending = "";
    private bool pasting;

    public TerminalInput()
    {
        decoder.StartInput(new TerminalInputOptions { TreatControlCAsInput = true });
        // Request unambiguous Ctrl+digit events on terminals supporting CSI u.
        Terminal.Write("\x1b[>1u");
        reader = Task.Run(Read);
    }

    public ValueTask<TerminalEvent> Next(CancellationToken token) => decoder.ReadEventAsync(token);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Descriptor; public short Events, Returned; }

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fd, nuint count, int timeout);
    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, byte[] buffer, nuint count);

    private void Read()
    {
        try
        {
            var fd = new PollFd { Events = 1 }; // stdin, POLLIN
            byte[] bytes = new byte[4096];
            char[] chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            var utf8 = Encoding.UTF8.GetDecoder();
            var size = Terminal.Size;
            while (!stop.IsCancellationRequested)
            {
                var current = Terminal.Size;
                if (current != size)
                {
                    size = current;
                    decoder.PushEvent(new TerminalResizeEvent { Size = current });
                }
                int ready = poll(ref fd, 1, 50);
                if (ready < 0 && Marshal.GetLastPInvokeError() == 4) continue; // interrupted
                if (ready == 0)
                {
                    if (!pasting && pending.Length > 0) Feed("", true);
                    continue;
                }
                if (ready < 0 || (fd.Returned & 1) == 0) break;
                int n = (int)read(0, bytes, (nuint)bytes.Length);
                if (n < 0 && Marshal.GetLastPInvokeError() == 4) continue;
                if (n <= 0) break;
                Feed(new string(chars, 0, utf8.GetChars(bytes, 0, n, chars, 0)), false);
            }
        }
        finally
        {
            if (!stop.IsCancellationRequested) decoder.PushEvent(new TerminalSignalEvent { Kind = TerminalSignalKind.Break });
        }
    }

    private void Feed(string text, bool idle)
    {
        text = pending + text;
        pending = "";
        int start = 0;
        for (int i = text.IndexOf('\x1b'); i >= 0; i = text.IndexOf('\x1b', i + 1))
        {
            var rest = text.AsSpan(i);
            if (!idle && (rest.Length == 1 || rest.SequenceEqual("\x1bO") || rest.SequenceEqual("\x1b[[") ||
                rest.StartsWith("\x1b[") && rest[2..].IndexOfAnyInRange('@', '~') < 0 && rest.Length < 64))
            {
                pending = text[i..];
                text = text[..i];
                break;
            }
            if (rest.StartsWith("\x1b[200~")) pasting = true;
            if (rest.StartsWith("\x1b[201~")) pasting = false;
            if (pasting) continue;
            var (replacement, length) = rest switch
            {
                ['\x1b', '[', '1', '2', '~', ..] => ("\x1bOQ", 5),
                ['\x1b', '[', '1', '3', '~', ..] => ("\x1bOR", 5),
                ['\x1b', '[', '1', '4', '~', ..] => ("\x1bOS", 5),
                ['\x1b', '[', '[', 'B', ..] => ("\x1bOQ", 4),
                ['\x1b', '[', '[', 'C', ..] => ("\x1bOR", 4),
                ['\x1b', '[', '[', 'D', ..] => ("\x1bOS", 4),
                ['\x1b', '[', 'Q', ..] => ("\x1bOQ", 3),
                ['\x1b', '[', 'R', ..] => ("\x1bOR", 3),
                ['\x1b', '[', 'S', ..] => ("\x1bOS", 3),
                // xterm modifyOtherKeys
                ['\x1b', '[', '2', '7', ';', '5', ';', '5', '0', '~', ..] => ("\x1bOQ", 10),
                ['\x1b', '[', '2', '7', ';', '5', ';', '5', '1', '~', ..] => ("\x1bOR", 10),
                ['\x1b', '[', '2', '7', ';', '5', ';', '5', '2', '~', ..] => ("\x1bOS", 10),
                _ => (null, 0)
            };
            if (replacement == null) continue;
            decoder.FeedInput(text.AsSpan(start, i - start), false);
            decoder.FeedInput(replacement, false);
            start = i + length;
        }
        decoder.FeedInput(text.AsSpan(start), idle);
    }

    public async ValueTask DisposeAsync()
    {
        Terminal.Write("\x1b[<u");
        Terminal.Flush();
        stop.Cancel();
        await reader;
        decoder.Dispose();
        stop.Dispose();
    }
}
