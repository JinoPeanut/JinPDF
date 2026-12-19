using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

sealed class EngineClient : IDisposable
{
    const int WarmUpTimeoutMilliseconds = 3000;
    readonly object gate = new object();
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    Process process;
    StreamWriter input;
    bool disposed;

    public void WarmUp()
    {
        lock (gate)
        {
            // A real request may have started this worker before the warm-up task ran.
            if (disposed || (process != null && !process.HasExited)) return;
            try
            {
                Start();
                Send(new { op = "ready" });
                var response = process.StandardOutput.ReadLineAsync();
                if (!response.Wait(WarmUpTimeoutMilliseconds))
                    throw new TimeoutException("PDF engine warm-up timed out.");
                var line = response.Result;
                var reply = line == null ? null : json.Deserialize<Dictionary<string, object>>(line);
                object result;
                var payload = reply != null && reply.TryGetValue("result", out result)
                    ? result as Dictionary<string, object> : null;
                object ready;
                if (payload == null || !payload.TryGetValue("ready", out ready) || !Equals(ready, true))
                    throw new InvalidOperationException("PDF engine did not acknowledge warm-up.");
            }
            catch (Exception error)
            {
                Debug.WriteLine(error.Message);
                Stop();
            }
        }
    }

    public Dictionary<string, object> Run(object request, Action<Dictionary<string, object>> progress = null)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("EngineClient");
            if (process == null || process.HasExited) Start();
            Send(request);
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                var reply = json.Deserialize<Dictionary<string, object>>(line);
                if (reply.ContainsKey("error")) throw new InvalidOperationException((string)reply["error"]);
                if (reply.ContainsKey("result")) return (Dictionary<string, object>)reply["result"];
                if (progress != null) progress((Dictionary<string, object>)reply["progress"]);
            }
            throw new InvalidOperationException("PDF 처리 프로그램이 종료되었습니다.");
        }
    }

    void Send(object request)
    {
        input.WriteLine(json.Serialize(request));
        input.Flush();
    }

    void Start()
    {
        Stop();
        var python = Path.Combine(root, "runtime", "python.exe");
        var script = Path.Combine(root, "engine.py");
        var start = new ProcessStartInfo(python, "-I -B -X utf8 \"" + script + "\"") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardInput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        process = Process.Start(start);
        input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
        process.BeginErrorReadLine();
    }

    public Bitmap Render(string path, int page, int pixels, string temporary, bool sharpen = false)
    {
        string output = Path.Combine(temporary, Guid.NewGuid().ToString("N") + ".png");
        try
        {
            Run(new { op = "render", path = path, page = page, pixels = pixels, sharpen = sharpen, @out = output });
            using (var decoded = new Bitmap(output)) return new Bitmap(decoded);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Stop();
        }
    }

    void Stop()
    {
        if (process == null) return;
        try
        {
            if (input != null)
            {
                try { input.Close(); }
                catch (IOException) { }
            }
            if (!process.WaitForExit(1000))
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        finally
        {
            process.Dispose();
            process = null;
            input = null;
        }
    }
}
