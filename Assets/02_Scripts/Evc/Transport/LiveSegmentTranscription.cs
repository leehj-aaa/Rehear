using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace Rehear.Evc.Transport
{
	internal sealed class LiveSegmentTranscription
	{
		private static readonly byte[] FinishMessage = Encoding.ASCII.GetBytes("finish");

		private readonly ClientWebSocket socket = new ClientWebSocket();

		private readonly CancellationTokenSource cancellation = new CancellationTokenSource();

		private readonly Task<bool> receive;

		private Task sendTail;

		private long boundaryCandidateAt;

		internal string RequestId { get; }

		internal bool HasBoundaryCandidate
		{
			get
			{
				long num = Interlocked.Read(ref boundaryCandidateAt);
				return num != 0L && (double)(Stopwatch.GetTimestamp() - num) <= (double)Stopwatch.Frequency * 0.65;
			}
		}

		internal LiveSegmentTranscription(Uri endpoint, string token, string requestId, Action<bool> hesitationChanged = null)
		{
			RequestId = requestId;
			socket.Options.SetRequestHeader("X-EVC-Session-Token", token);
			cancellation.CancelAfter(TimeSpan.FromSeconds(35.0));
			receive = ReceiveAsync(sendTail = ConnectAsync(endpoint), hesitationChanged);
		}

		internal void AppendPooledPcm(byte[] pcm, int length)
		{
			sendTail = SendAfterAsync(sendTail, pcm, length);
		}

		internal Task<bool> FinishAsync()
		{
			cancellation.CancelAfter(TimeSpan.FromSeconds(3.0));
			return CompleteAsync(finish: true);
		}

		internal void Discard()
		{
			cancellation.Cancel();
			CompleteAsync(finish: false);
		}

		private async Task ConnectAsync(Uri endpoint)
		{
			await socket.ConnectAsync(endpoint, cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
		}

		private async Task SendAfterAsync(Task previous, byte[] pcm, int length)
		{
			try
			{
				await previous.ConfigureAwait(continueOnCapturedContext: false);
				await socket.SendAsync(new ArraySegment<byte>(pcm, 0, length), WebSocketMessageType.Binary, endOfMessage: true, cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(pcm, clearArray: true);
			}
		}

		private async Task<bool> ReceiveAsync(Task connected, Action<bool> hesitationChanged)
		{
			try
			{
				await connected.ConfigureAwait(continueOnCapturedContext: false);
				byte[] signal = new byte[1];
				while (true)
				{
					WebSocketReceiveResult result = await socket.ReceiveAsync(new ArraySegment<byte>(signal), cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
					if (result.MessageType != WebSocketMessageType.Binary || !result.EndOfMessage || result.Count != 1)
					{
						return false;
					}
					if (signal[0] == 1)
					{
						return true;
					}
					byte b = signal[0];
					if (b == 4 || b == 5)
					{
						Interlocked.Exchange(ref boundaryCandidateAt, (signal[0] == 4) ? Stopwatch.GetTimestamp() : 0);
						continue;
					}
					b = signal[0];
					if (b != 2 && b != 3)
					{
						break;
					}
					hesitationChanged?.Invoke(signal[0] == 2);
				}
				return false;
			}
			catch (Exception error) when (IsStreamFailure(error))
			{
				return false;
			}
		}

		private async Task<bool> CompleteAsync(bool finish)
		{
			object obj = null;
			int num = 0;
			bool result = default;
			try
			{
				try
				{
					await sendTail.ConfigureAwait(continueOnCapturedContext: false);
					if (!finish)
					{
						result = false;
					}
					else
					{
						await socket.SendAsync(new ArraySegment<byte>(FinishMessage), WebSocketMessageType.Text, endOfMessage: true, cancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
						result = await receive.ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				catch (Exception error) when (IsStreamFailure(error))
				{
					result = false;
				}
				num = 1;
			}
			catch (Exception obj2)
			{
				obj = obj2;
			}
			cancellation.Cancel();
			await receive.ConfigureAwait(continueOnCapturedContext: false);
			socket.Dispose();
			cancellation.Dispose();
			object obj3 = obj;
			if (obj3 != null)
			{
				if (!(obj3 is Exception source))
				{
					throw (Exception)obj3;
				}
				ExceptionDispatchInfo.Capture(source).Throw();
			}
			bool result2 = default;
			if (num != 1)
			{
				return result2;
			}
			return result;
		}

		private static bool IsStreamFailure(Exception error)
		{
			return error is OperationCanceledException || error is WebSocketException || error is IOException || error is InvalidOperationException || error is NotSupportedException || error is HttpRequestException;
		}
	}
}
