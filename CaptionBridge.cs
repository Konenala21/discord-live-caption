// Serves caption.html on localhost and streams one app's audio to it over a WebSocket.
using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceSubtitle
{
    static class CaptionBridge
    {
        const int ChunkBytes = ProcessLoopback.SampleRate * ProcessLoopback.BytesPerFrame / 10; // 100 ms

        public static string Origin { get; private set; }
        static string target;

        // Windows rejects a second loopback capture of the same process (E_UNEXPECTED),
        // so only the newest page gets audio.
        static readonly object captureLock = new object();
        static int latestConnection;

        // Serves on a background thread. Throws HttpListenerException when the port is taken.
        public static void Start(int port, string captureTarget)
        {
            Origin = "http://localhost:" + port;
            target = captureTarget;
            var listener = new HttpListener();
            listener.Prefixes.Add(Origin + "/");
            listener.Start();
            var thread = new Thread(() =>
            {
                while (true)
                {
                    HttpListenerContext context = listener.GetContext();
                    Task.Run(() => Handle(context));
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        static async Task Handle(HttpListenerContext context)
        {
            try
            {
                string path = context.Request.Url.AbsolutePath;
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " request " + context.Request.Url.PathAndQuery);
                if (path == "/audio" && context.Request.IsWebSocketRequest)
                {
                    // Only our own page may listen, otherwise any website could read the audio.
                    if (context.Request.Headers["Origin"] != Origin)
                    {
                        Reply(context, 403, "text/plain", new byte[0]);
                        return;
                    }
                    var accepted = await context.AcceptWebSocketAsync(null);
                    var thread = new Thread(() => Stream(accepted.WebSocket));
                    thread.IsBackground = true;
                    thread.SetApartmentState(ApartmentState.MTA);
                    thread.Start();
                    return;
                }
                if (path == "/")
                {
                    string page = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "caption.html");
                    Reply(context, 200, "text/html; charset=utf-8", File.ReadAllBytes(page));
                    return;
                }
                Reply(context, 404, "text/plain", new byte[0]);
            }
            catch (Exception error)
            {
                Console.WriteLine("Request failed: " + error.Message);
            }
        }

        static void Reply(HttpListenerContext context, int status, string type, byte[] body)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = type;
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.ContentLength64 = body.Length;
            context.Response.OutputStream.Write(body, 0, body.Length);
            context.Response.Close();
        }

        static void Send(WebSocket socket, byte[] data, int count, WebSocketMessageType type)
        {
            // The timeout stops a stalled page from holding the capture forever.
            using (var timeout = new CancellationTokenSource(5000))
            {
                socket.SendAsync(new ArraySegment<byte>(data, 0, count), type, true, timeout.Token).Wait();
            }
        }

        static void SendStatus(WebSocket socket, string message)
        {
            byte[] data = Encoding.UTF8.GetBytes(message);
            Send(socket, data, data.Length, WebSocketMessageType.Text);
        }

        static bool IsLatest(int connection)
        {
            return connection == Volatile.Read(ref latestConnection);
        }

        // The page reconnects when this ends, unless it was told that another page took over.
        static void Stream(WebSocket socket)
        {
            int connection = Interlocked.Increment(ref latestConnection);
            try
            {
                lock (captureLock)
                {
                    if (IsLatest(connection)) CaptureTo(socket, connection);
                }
                if (!IsLatest(connection)) SendStatus(socket, "replaced");
                socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).Wait();
            }
            catch (Exception error)
            {
                Exception cause = error is AggregateException ? error.GetBaseException() : error;
                Console.WriteLine("Capture stopped: " + cause.Message);
            }
            finally
            {
                socket.Dispose();
            }
        }

        static void CaptureTo(WebSocket socket, int connection)
        {
            uint processId = ProcessTree.Resolve(target);
            if (processId == 0)
            {
                SendStatus(socket, "waiting");
            }
            else
            {
                Console.WriteLine("Page connected, capturing PID " + processId);
                SendStatus(socket, "capturing");
                var pending = new byte[ChunkBytes];
                int used = 0;
                ProcessLoopback.Capture(processId, chunk =>
                {
                    for (int offset = 0; offset < chunk.Length; )
                    {
                        int count = Math.Min(chunk.Length - offset, pending.Length - used);
                        Buffer.BlockCopy(chunk, offset, pending, used, count);
                        offset += count;
                        used += count;
                        if (used == pending.Length)
                        {
                            Send(socket, pending, used, WebSocketMessageType.Binary);
                            used = 0;
                        }
                    }
                    return socket.State == WebSocketState.Open && IsLatest(connection);
                });
            }
        }
    }
}
