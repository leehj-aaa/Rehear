using System.Buffers.Binary;
using System.Text;
using System;
using UnityEngine;

namespace Rehear.Evc.Audio
{
	public static class WavEncoder
	{
		private static readonly byte[] RiffHeader = Encoding.ASCII.GetBytes("RIFF");

		private static readonly byte[] WaveFormatHeader = Encoding.ASCII.GetBytes("WAVEfmt ");

		private static readonly byte[] DataHeader = Encoding.ASCII.GetBytes("data");

		internal static void EncodeRawPcm16(ReadOnlySpan<float> samples, Span<byte> data)
		{
			for (int i = 0; i < samples.Length; i++)
			{
				short num = Quantize(samples[i]);
				data[i * 2] = (byte)num;
				data[i * 2 + 1] = (byte)(num >> 8);
			}
		}

		private static short Quantize(float sample)
		{
			return (short)Mathf.RoundToInt(Mathf.Clamp(sample, -1f, 1f) * 32767f);
		}

		public static byte[] EncodePcm16(float[] samples, int channels, int sampleRate)
		{
			return EncodePcm16(MemoryExtensions.AsSpan(samples), channels, sampleRate);
		}

		internal static byte[] EncodePcm16(ReadOnlySpan<float> samples, int channels, int sampleRate)
		{
			if (samples.IsEmpty)
			{
				return Array.Empty<byte>();
			}
			channels = Math.Max(1, channels);
			sampleRate = Math.Max(8000, sampleRate);
			int num = samples.Length * 2;
			byte[] array = new byte[44 + num];
			MemoryExtensions.AsSpan(RiffHeader).CopyTo(array);
			BinaryPrimitives.WriteInt32LittleEndian(MemoryExtensions.AsSpan(array, 4), 36 + num);
			MemoryExtensions.AsSpan(WaveFormatHeader).CopyTo(MemoryExtensions.AsSpan(array, 8));
			BinaryPrimitives.WriteInt32LittleEndian(MemoryExtensions.AsSpan(array, 16), 16);
			BinaryPrimitives.WriteInt16LittleEndian(MemoryExtensions.AsSpan(array, 20), 1);
			BinaryPrimitives.WriteInt16LittleEndian(MemoryExtensions.AsSpan(array, 22), (short)channels);
			BinaryPrimitives.WriteInt32LittleEndian(MemoryExtensions.AsSpan(array, 24), sampleRate);
			BinaryPrimitives.WriteInt32LittleEndian(MemoryExtensions.AsSpan(array, 28), sampleRate * channels * 2);
			BinaryPrimitives.WriteInt16LittleEndian(MemoryExtensions.AsSpan(array, 32), (short)(channels * 2));
			BinaryPrimitives.WriteInt16LittleEndian(MemoryExtensions.AsSpan(array, 34), 16);
			MemoryExtensions.AsSpan(DataHeader).CopyTo(MemoryExtensions.AsSpan(array, 36));
			BinaryPrimitives.WriteInt32LittleEndian(MemoryExtensions.AsSpan(array, 40), num);
			EncodeRawPcm16(samples, MemoryExtensions.AsSpan(array, 44));
			return array;
		}
	}
}
