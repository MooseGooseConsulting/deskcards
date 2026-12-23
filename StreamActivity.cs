using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace DeskCards;

internal sealed class StreamActivity
{
    private readonly int session = Process.GetCurrentProcess().SessionId;
    private readonly StreamSessionLog[] hostLogs;

    public StreamActivity()
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        hostLogs = [
            new(Path.Combine(programs, "Apollo", "config", "sunshine.log")),
            new(Path.Combine(programs, "Sunshine", "config", "sunshine.log")),
        ];
    }

    public bool IsActive()
    {
        int host = FindProcess("sunshine");
        bool hosting = false;
        foreach (var log in hostLogs)
            hosting |= log.HasClients(host);
        return hosting || FindProcess("Moonlight") != 0;
    }

    private int FindProcess(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            foreach (var process in processes)
            {
                try { if (process.SessionId == session) return process.Id; }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
            return 0;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }
}

internal sealed class StreamSessionLog(string path)
{
    private const int MaxRead = 2 * 1024 * 1024;
    private long offset;
    private string partialLine = "";
    private DateTime created;
    private int host;
    private int clients;

    public bool HasClients(int hostProcess)
    {
        if (host != hostProcess)
        {
            host = hostProcess;
            Reset();
        }
        if (host == 0) return false;

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var creation = File.GetCreationTimeUtc(file.SafeFileHandle);
            long length = file.Length;
            if (creation != created || length < offset || length - offset > MaxRead)
            {
                Reset(Math.Max(0, length - MaxRead));
                created = creation;
            }
            if (length == offset) return clients > 0;

            file.Position = offset;
            byte[] bytes = new byte[(int)(length - offset)];
            int count = file.ReadAtLeast(bytes, bytes.Length, false);
            offset += count;
            string content = partialLine + Encoding.UTF8.GetString(bytes, 0, count);
            var remaining = content.AsSpan();
            int newline;
            while ((newline = remaining.IndexOf('\n')) >= 0)
            {
                Apply(remaining[..newline].TrimEnd());
                remaining = remaining[(newline + 1)..];
            }
            partialLine = remaining.Length <= 1024 ? remaining.ToString() : "";
        }
        catch (FileNotFoundException) { Reset(); }
        catch (DirectoryNotFoundException) { Reset(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        return clients > 0;
    }

    private void Apply(ReadOnlySpan<char> line)
    {
        const string boundary = "]: Info: ";
        int marker = line.IndexOf(boundary, StringComparison.Ordinal);
        if (marker < 0 || !line.StartsWith("[")) return;
        var message = line[(marker + boundary.Length)..];
        if (message.SequenceEqual("CLIENT CONNECTED")) clients++;
        if (message.SequenceEqual("CLIENT DISCONNECTED")) clients = Math.Max(0, clients - 1);
        if (message.StartsWith("Apollo version", StringComparison.Ordinal) ||
            message.StartsWith("Sunshine version", StringComparison.Ordinal))
            clients = 0;
    }

    private void Reset(long start = 0)
    {
        offset = start;
        clients = 0;
        partialLine = "";
    }
}
