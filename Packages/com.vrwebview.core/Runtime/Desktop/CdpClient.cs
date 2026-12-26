#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VrWebView.Desktop
{
    /// <summary>
    /// Minimal Chrome DevTools Protocol connection. Sends are thread safe and go out in call order;
    /// events and reply callbacks run on the receive thread.
    /// </summary>
    sealed class CdpClient : IDisposable
    {
        readonly ClientWebSocket _socket = new ClientWebSocket();
        readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        readonly ConcurrentQueue<string> _outgoing = new ConcurrentQueue<string>();
        readonly SemaphoreSlim _outgoingSignal = new SemaphoreSlim(0);
        readonly ConcurrentDictionary<int, Action<JObject>> _pending = new ConcurrentDictionary<int, Action<JObject>>();
        int _nextId;
        volatile bool _closed;

        /// <summary>(method, params, sessionId)</summary>
        public event Action<string, JObject, string> Event;
        /// <summary>The connection dropped without Dispose being called.</summary>
        public event Action Closed;

        public async Task ConnectAsync(Uri uri, CancellationToken token)
        {
            await _socket.ConnectAsync(uri, token).ConfigureAwait(false);
            _ = Task.Run(SendLoop);
            _ = Task.Run(ReceiveLoop);
        }

        /// <param name="reply">Receives the whole reply message (with "result" or "error"), or null if disconnected.</param>
        public void Send(string method, JObject parameters = null, string sessionId = null, Action<JObject> reply = null)
        {
            if (_closed)
            {
                reply?.Invoke(null);
                return;
            }
            var id = Interlocked.Increment(ref _nextId);
            var message = new JObject { ["id"] = id, ["method"] = method };
            if (parameters != null) message["params"] = parameters;
            if (sessionId != null) message["sessionId"] = sessionId;
            if (reply != null) _pending[id] = reply;
            _outgoing.Enqueue(message.ToString(Formatting.None));
            _outgoingSignal.Release();
        }

        /// <summary>Returns the "result" object, or throws if the browser reports an error.</summary>
        public Task<JObject> CallAsync(string method, JObject parameters = null, string sessionId = null)
        {
            var completion = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            Send(method, parameters, sessionId, message =>
            {
                if (message == null) completion.TrySetException(new IOException("Browser disconnected during " + method));
                else if (message["error"] != null)
                    completion.TrySetException(new IOException(method + " failed: " + (string)message["error"]["message"]));
                else completion.TrySetResult(message["result"] as JObject ?? new JObject());
            });
            return completion.Task;
        }

        async Task SendLoop()
        {
            try
            {
                while (!_cancel.IsCancellationRequested)
                {
                    await _outgoingSignal.WaitAsync(_cancel.Token).ConfigureAwait(false);
                    if (!_outgoing.TryDequeue(out var text)) continue;
                    var bytes = Encoding.UTF8.GetBytes(text);
                    await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cancel.Token)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception) { OnDisconnected(); }
        }

        async Task ReceiveLoop()
        {
            var buffer = new byte[64 * 1024];
            var assembled = new MemoryStream();
            try
            {
                while (!_cancel.IsCancellationRequested)
                {
                    assembled.SetLength(0);
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cancel.Token)
                            .ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close) return;
                        assembled.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    Dispatch(Encoding.UTF8.GetString(assembled.GetBuffer(), 0, (int)assembled.Length));
                }
            }
            catch (Exception) { }
            finally { OnDisconnected(); }
        }

        void Dispatch(string text)
        {
            try
            {
                JObject message;
                // Keep strings as they are: by default Json.NET turns date-like strings (page titles) into dates.
                using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
                    message = JObject.Load(reader);

                var id = message["id"];
                if (id != null)
                {
                    if (_pending.TryRemove((int)id, out var reply)) reply(message);
                }
                else
                {
                    Event?.Invoke((string)message["method"], message["params"] as JObject ?? new JObject(),
                        (string)message["sessionId"]);
                }
            }
            catch (Exception e) { UnityEngine.Debug.LogException(e); }
        }

        void OnDisconnected()
        {
            var expected = _cancel.IsCancellationRequested;
            lock (_pending)
            {
                if (_closed) return;
                _closed = true;
            }
            foreach (var id in _pending.Keys)
                if (_pending.TryRemove(id, out var reply)) reply(null);
            if (!expected) Closed?.Invoke();
        }

        public void Dispose()
        {
            if (_cancel.IsCancellationRequested) return;
            _cancel.Cancel();
            _socket.Abort();
            _socket.Dispose();
            OnDisconnected();
        }
    }
}
#endif
