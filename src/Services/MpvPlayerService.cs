using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace CoastalCommandCenter.Services;

/// <summary>
/// Manages mpv subprocesses for YouTube feed playback.
/// Each feed gets its own mpv process embedded into a native X11 window via --wid.
/// </summary>
public sealed class MpvPlayerService
{
    private sealed record ActiveSession(Process Process, string IpcPath);

    private const string MpvBinaryPath = "/usr/bin/mpv";

    private readonly ConcurrentDictionary<string, ActiveSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Spawns an mpv process that renders into the given native window.
    /// mpv handles YouTube URL resolution internally (via its built-in yt-dlp support).
    /// </summary>
    public void Start(string feedId, nint windowId, string url)
    {
        Stop(feedId);

        if (windowId == 0)
        {
            Console.WriteLine($"[mpv] Skipping {feedId}: native window handle is 0.");
            return;
        }

        Console.WriteLine($"[mpv] Embedding into X11 window 0x{windowId:X} ({windowId}) for {feedId}");
        Console.WriteLine($"[mpv] URL: {url}");

        var ipcPath = BuildIpcPath();
        var psi = CreateStartInfo(windowId, url, ipcPath);

        try
        {
            var process = Process.Start(psi);
            if (process == null) return;

            _sessions[feedId] = new ActiveSession(process, ipcPath);
            Console.WriteLine($"[mpv] Started PID {process.Id} for {feedId}");
            BeginLogging(process, feedId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[mpv] Failed to start for {feedId}: {ex.Message}");
        }
    }

    private static ProcessStartInfo CreateStartInfo(nint windowId, string url, string ipcPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = MpvBinaryPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // Force X11 mode so --wid embedding works (Wayland doesn't support --wid).
        psi.Environment["WAYLAND_DISPLAY"] = "";
        psi.Environment["DISPLAY"] = Environment.GetEnvironmentVariable("DISPLAY") ?? ":0";

        psi.ArgumentList.Add($"--wid={windowId}");
        psi.ArgumentList.Add("--vo=gpu");
        psi.ArgumentList.Add("--gpu-context=x11egl");
        psi.ArgumentList.Add("--mute");
        psi.ArgumentList.Add("--osd-level=0");
        psi.ArgumentList.Add("--no-input-default-bindings");
        psi.ArgumentList.Add("--no-input-cursor");
        psi.ArgumentList.Add($"--input-ipc-server={ipcPath}");
        psi.ArgumentList.Add("--ytdl-format=best[protocol=m3u8][height<=480]/best[height<=480]");
        psi.ArgumentList.Add(url);

        return psi;
    }

    private static void BeginLogging(Process process, string feedId)
    {
        // Capture stdout/stderr asynchronously for debugging.
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Console.WriteLine($"[mpv/{feedId}] {e.Data}");
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Console.WriteLine($"[mpv/{feedId}] {e.Data}");
        };

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    /// <summary>Kills the mpv process for the given feed.</summary>
    public void Stop(string feedId)
    {
        if (_sessions.TryRemove(feedId, out var session))
        {
            try
            {
                if (!session.Process.HasExited)
                {
                    session.Process.Kill();
                    Console.WriteLine($"[mpv] Killed PID {session.Process.Id} for {feedId}");
                }
            }
            catch { /* best-effort */ }
            finally
            {
                session.Process.Dispose();
                TryDeleteIpcSocket(session.IpcPath);
            }
        }
    }

    public async Task<bool> CaptureFrameAsync(string feedId, string filePath, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(feedId, out var session))
        {
            return false;
        }

        if (session.Process.HasExited)
        {
            Stop(feedId);
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? AppContext.BaseDirectory);

        try
        {
            await WaitForIpcSocketAsync(session.IpcPath, ct);
            return await SendScreenshotCommandAsync(session.IpcPath, filePath, ct);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[mpv] Snapshot failed for {feedId}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Kills all active mpv processes.</summary>
    public void StopAll()
    {
        foreach (var id in _sessions.Keys.ToList())
            Stop(id);
    }

    private static string BuildIpcPath()
    {
        return Path.Combine(Path.GetTempPath(), $"ccc-mpv-{Guid.NewGuid():N}.sock");
    }

    private static async Task<bool> SendScreenshotCommandAsync(string ipcPath, string filePath, CancellationToken ct)
    {
        const int requestId = 1;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(ipcPath), timeoutCts.Token);

        await using var stream = new NetworkStream(socket, ownsSocket: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, leaveOpen: true);

        var payload = JsonSerializer.Serialize(new
        {
            command = new object[] { "screenshot-to-file", filePath, "video" },
            request_id = requestId
        });

        await writer.WriteLineAsync(payload);

        while (!timeoutCts.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(timeoutCts.Token);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!root.TryGetProperty("request_id", out var requestIdElement) || requestIdElement.GetInt32() != requestId)
            {
                continue;
            }

            return root.TryGetProperty("error", out var errorElement)
                && string.Equals(errorElement.GetString(), "success", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static async Task WaitForIpcSocketAsync(string ipcPath, CancellationToken ct)
    {
        var startedAt = DateTime.UtcNow;
        while (!File.Exists(ipcPath))
        {
            if (DateTime.UtcNow - startedAt > TimeSpan.FromSeconds(2))
            {
                throw new TimeoutException("mpv IPC socket was not created in time.");
            }

            await Task.Delay(50, ct);
        }
    }

    private static void TryDeleteIpcSocket(string ipcPath)
    {
        try
        {
            if (File.Exists(ipcPath))
            {
                File.Delete(ipcPath);
            }
        }
        catch
        {
            // Ignore best-effort cleanup failures.
        }
    }
}
