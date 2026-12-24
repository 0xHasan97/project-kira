using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kira.Core;

namespace Kira.Voice;

/// <summary>
/// Launches a loopback llama-server for an owner-chosen .gguf file. The model file must match
/// its pinned SHA-256 first. Arguments go through ArgumentList, never a shell.
/// </summary>
public sealed class LocalLlmServer : IDisposable
{
    private Process? _process;
    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/v1";
    public bool IsRunning => _process is { HasExited: false };

    public LocalLlmServer(int? port = null) => Port = port ?? FreePort();

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public static List<string> BuildArgs(string modelPath, int port, int? gpuLayers = null)
    {
        var args = new List<string>
        {
            "--model", modelPath, "--host", "127.0.0.1", "--port", port.ToString(),
            "--ctx-size", "8192", "--parallel", "1"
        };
        if (gpuLayers is { } n) { args.Add("--n-gpu-layers"); args.Add(n.ToString()); }
        return args;
    }

    public static string? VerifyModel(string modelPath, string expectedSha256) =>
        UpdateService.VerifyFile(modelPath, expectedSha256);

    /// <summary>Starts llama-server; throws with a clear message when the pin fails or the tool is missing.</summary>
    public void Start(string command, string modelPath, string expectedSha256, int? gpuLayers = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) throw new InvalidOperationException("No local model path set.");
        var pin = VerifyModel(modelPath, expectedSha256);
        if (pin is not null) throw new InvalidOperationException($"Model not started: {pin}.");
        var exe = string.IsNullOrWhiteSpace(command) ? "llama-server" : command.Trim();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in BuildArgs(modelPath, Port, gpuLayers)) psi.ArgumentList.Add(a);
        try { _process = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(
                $"Local model tool not found: {exe}. Install llama.cpp (llama-server) or set its command in Settings.");
        }
    }

    public void Dispose()
    {
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch { }
        _process?.Dispose();
        _process = null;
    }
}
