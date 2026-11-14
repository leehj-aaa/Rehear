using System;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Rehear.Evc.Transport
{
    internal sealed class LiveSegmentTranscription
    {
        private static readonly byte[] FinishMessage = System.Text.Encoding.ASCII.GetBytes("finish");
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private Task sendTail;

        internal string RequestId { get; }

        internal LiveSegmentTranscription(Uri endpoint, string token, string requestId)
        {
            RequestId = requestId;
            socket.Options.SetRequestHeader("X-EVC-Session-Token", token);
            cancellation.CancelAfter(TimeSpan.FromSeconds(35));
            sendTail = ConnectAsync(endpoint);
        }

        internal void Append(byte[] pcm) => sendTail = SendAfterAsync(sendTail, pcm);

        internal Task<bool> FinishAsync()
        {
            cancellation.CancelAfter(TimeSpan.FromSeconds(3));
            return CompleteAsync(finish: true);
        }

        internal void Discard()
        {
            cancellation.Cancel();
            _ = CompleteAsync(finish: false);
        }

        private async Task ConnectAsync(Uri endpoint) =>
            await socket.ConnectAsync(endpoint, cancellation.Token).ConfigureAwait(false);

        private async Task SendAfterAsync(Task previous, byte[] pcm)
        {
            await previous.ConfigureAwait(false);
            await socket.SendAsync(new ArraySegment<byte>(pcm), WebSocketMessageType.Binary,
                true, cancellation.Token).ConfigureAwait(false);
        }

        private async Task<bool> CompleteAsync(bool finish)
        {
            try
            {
                await sendTail.ConfigureAwait(false);
                if (!finish) return false;

                await socket.SendAsync(new ArraySegment<byte>(FinishMessage), WebSocketMessageType.Text,
                    true, cancellation.Token).ConfigureAwait(false);
                var ack = new byte[1];
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(ack), cancellation.Token).ConfigureAwait(false);
                return result.MessageType == WebSocketMessageType.Binary && result.EndOfMessage &&
                    result.Count == 1 && ack[0] == 1;
            }
            catch (Exception error) when (error is OperationCanceledException || error is WebSocketException ||
                error is IOException || error is InvalidOperationException || error is NotSupportedException ||
                error is System.Net.Http.HttpRequestException)
            {
                return false;
            }
            finally
            {
                socket.Dispose();
                cancellation.Dispose();
            }
        }
    }
}
