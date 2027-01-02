using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SokuLauncher.Tests.Support
{
    /// <summary>Minimal HTTP/1.1 server on 127.0.0.1. Raw sockets, so Content-Length can be left out.</summary>
    public sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
        private readonly Dictionary<string, int?> lengths = new Dictionary<string, int?>();
        private readonly Dictionary<string, bool> stalled = new Dictionary<string, bool>();
        private readonly ManualResetEventSlim stopped = new ManualResetEventSlim();

        public ConcurrentQueue<string> Requests { get; } = new ConcurrentQueue<string>();
        public string Url { get; }
        public event Action RequestReceived;

        public LoopbackServer()
        {
            listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            _ = AcceptLoop();
        }

        /// <summary>Paths that were not added answer 404. Add everything before the first request.</summary>
        public string Add(string path, byte[] body)
        {
            return Add(path, body, body.Length);
        }

        /// <param name="contentLength">null leaves the header out, a larger value than the body simulates a connection that breaks off.</param>
        public string Add(string path, byte[] body, int? contentLength)
        {
            files["/" + path] = body;
            lengths["/" + path] = contentLength;
            return Url + path;
        }

        /// <summary>Keeps the connection open without ever finishing the answer.</summary>
        public string AddStalled(string path, bool sendHeaders)
        {
            stalled["/" + path] = sendHeaders;
            return Add(path, new byte[1], 100);
        }

        public static byte[] Zip(params (string Name, string Content)[] entries)
        {
            using (var stream = new MemoryStream())
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (var entry in entries)
                    {
                        using (var writer = new StreamWriter(zip.CreateEntry(entry.Name).Open())) writer.Write(entry.Content);
                    }
                }
                return stream.ToArray();
            }
        }

        private async Task AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                catch (InvalidOperationException) { return; }
                _ = Task.Run(() => Answer(client));
            }
        }

        private void Answer(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream);
                string path = (reader.ReadLine() ?? "GET / ").Split(' ')[1];
                while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                Requests.Enqueue(path);
                RequestReceived?.Invoke();

                bool stall = stalled.TryGetValue(path, out bool sendHeaders);
                if (stall && !sendHeaders)
                {
                    stopped.Wait();
                    return;
                }

                bool found = files.TryGetValue(path, out byte[] body);
                if (!found) body = new byte[0];
                int? length = found ? lengths[path] : 0;
                string head = (found ? "HTTP/1.1 200 OK\r\n" : "HTTP/1.1 404 Not Found\r\n")
                    + (length == null ? "" : $"Content-Length: {length}\r\n")
                    + "Connection: close\r\n\r\n";
                byte[] headBytes = Encoding.ASCII.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);
                stream.Write(body, 0, body.Length);
                if (stall) stopped.Wait();
            }
        }

        public void Dispose()
        {
            listener.Stop();
            stopped.Set();
        }
    }
}
