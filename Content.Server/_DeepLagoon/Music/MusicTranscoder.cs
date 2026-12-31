using System.IO;
using NLayer;
using OggVorbisEncoder;
using Robust.Shared.Log;

namespace Content.Server._DeepLagoon.Music;

public static class MusicTranscoder
{
    public const int TargetSampleRate = 22050;
    public const int MaxSampleRate = 44100;

    public static DecodedTrack? ToOgg(byte[] compressed, ISawmill sawmill, int maxSampleRate, bool mono,
        float quality, long maxPcmBytes = 256L * 1024 * 1024)
    {
        var decoded = ToPcm(compressed, sawmill, maxPcmBytes);
        if (decoded == null)
            return null;

        try
        {
            var targetRate = Math.Min(decoded.SampleRate, maxSampleRate);
            var targetChannels = mono ? 1 : decoded.Channels;
            var pcm = Downmix(decoded.Pcm, decoded.Channels, decoded.SampleRate, targetRate, mono);
            var ogg = EncodeOgg(pcm, targetRate, targetChannels, quality);

            if (ogg.Length == 0)
            {
                sawmill.Warning("Ogg encode produced no data");
                return null;
            }

            return new DecodedTrack(ogg, targetRate, targetChannels, decoded.Duration, true);
        }
        catch (Exception e)
        {
            sawmill.Warning("Ogg encode failed: {Error}", e.GetType().Name);
            return null;
        }
    }

    private static byte[] EncodeOgg(short[][] samples, int sampleRate, int channels, float quality)
    {
        var info = VorbisInfo.InitVariableBitRate(channels, sampleRate, Math.Clamp(quality, -0.1f, 1f));
        var comments = new Comments();

        var stream = new OggStream(1);
        stream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        stream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(comments));
        stream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));

        var processing = ProcessingState.Create(info);
        var frames = samples[0].Length;

        using var output = new MemoryStream();
        var channelsData = new float[channels][];
        for (var c = 0; c < channels; c++)
            channelsData[c] = new float[frames];

        for (var c = 0; c < channels; c++)
        {
            var channel = channelsData[c];
            var source = samples[c];

            for (var i = 0; i < frames; i++)
                channel[i] = source[i] / 32768f;
        }

        processing.WriteData(channelsData, frames, 0);
        processing.WriteEndOfStream();

        OggPacket packet;
        while (processing.PacketOut(out packet))
        {
            stream.PacketIn(packet);
            DrainPages(stream, output, false);
        }

        DrainPages(stream, output, true);
        return output.ToArray();
    }

    private static void DrainPages(OggStream stream, MemoryStream output, bool force)
    {
        OggPage page;

        while (stream.PageOut(out page, force))
        {
            output.Write(page.Header, 0, page.Header.Length);
            output.Write(page.Body, 0, page.Body.Length);
        }
    }

    private static short[][] Downmix(byte[] source, int sourceChannels, int sourceRate, int maxSampleRate, bool mono)
    {
        var targetChannels = mono ? 1 : sourceChannels;
        var targetRate = Math.Min(sourceRate, maxSampleRate);

        var frames = source.Length / (sourceChannels * 2);
        var ratio = sourceRate / (double) targetRate;
        var targetFrames = Math.Max(1, (int) (frames / ratio));

        var result = new short[targetChannels][];
        for (var c = 0; c < targetChannels; c++)
            result[c] = new short[targetFrames];

        for (var i = 0; i < targetFrames; i++)
        {
            var start = (int) (i * ratio);
            var end = (int) ((i + 1) * ratio);
            if (end <= start)
                end = start + 1;

            if (end > frames)
                end = frames;

            for (var c = 0; c < targetChannels; c++)
            {
                long sum = 0;
                var count = 0;

                for (var s = start; s < end; s++)
                {
                    if (mono)
                    {
                        for (var sc = 0; sc < sourceChannels; sc++)
                        {
                            var offset = (s * sourceChannels + sc) * 2;
                            if (offset + 1 >= source.Length)
                                continue;

                            sum += (short) (source[offset] | (source[offset + 1] << 8));
                            count++;
                        }
                    }
                    else
                    {
                        var offset = (s * sourceChannels + c) * 2;
                        if (offset + 1 >= source.Length)
                            continue;

                        sum += (short) (source[offset] | (source[offset + 1] << 8));
                        count++;
                    }
                }

                result[c][i] = count > 0 ? (short) (sum / count) : (short) 0;
            }
        }

        return result;
    }

    public static PcmTrack? ToPcm(byte[] compressed, ISawmill sawmill, long maxPcmBytes = 256L * 1024 * 1024)
    {
        try
        {
            using var input = new MemoryStream(compressed, false);
            using var mpeg = new MpegFile(input);

            var channels = mpeg.Channels;
            var sampleRate = mpeg.SampleRate;
            if (channels <= 0 || sampleRate <= 0)
            {
                sawmill.Warning("Transcode failed: unusable stream header");
                return null;
            }

            var bytesPerSampleFrame = channels * 2;
            var maxFrames = maxPcmBytes / bytesPerSampleFrame;

            using var pcm = new MemoryStream();
            var buffer = new float[Math.Max(sampleRate / 4, 4096)];
            long frames = 0;
            while (true)
            {
                var read = mpeg.ReadSamples(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;

                frames += read / channels;
                if (frames > maxFrames)
                {
                    sawmill.Warning("Transcode aborted: decoded audio exceeds {Limit} MiB",
                        maxPcmBytes / (1024 * 1024));
                    return null;
                }

                for (var i = 0; i < read; i++)
                {
                    var value = buffer[i];
                    if (value > 1f) value = 1f;
                    else if (value < -1f) value = -1f;

                    var sample = (short) (value * short.MaxValue);
                    pcm.WriteByte((byte) (sample & 0xFF));
                    pcm.WriteByte((byte) ((sample >> 8) & 0xFF));
                }
            }

            if (pcm.Length == 0)
            {
                sawmill.Warning("Transcode produced no samples");
                return null;
            }

            return new PcmTrack(pcm.ToArray(), sampleRate, channels);
        }
        catch (Exception e)
        {
            sawmill.Warning("Transcode failed: {Error}", e.GetType().Name);
            return null;
        }
    }

    public static DecodedTrack? ToWav(byte[] compressed, ISawmill sawmill, long maxPcmBytes = 256L * 1024 * 1024)
    {
        var decoded = ToPcm(compressed, sawmill, maxPcmBytes);
        if (decoded == null)
            return null;

        var wav = WrapWav(decoded.Pcm, decoded.SampleRate, decoded.Channels);
        return new DecodedTrack(wav, decoded.SampleRate, decoded.Channels, decoded.Duration);
    }

    public static byte[] WrapWav(byte[] pcm, int sampleRate, int channels)
    {
        const short bitsPerSample = 16;
        var blockAlign = (short) (channels * bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;

        var wav = new byte[44 + pcm.Length];

        "RIFF"u8.CopyTo(wav.AsSpan(0));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), 36 + pcm.Length);
        "WAVE"u8.CopyTo(wav.AsSpan(8));

        "fmt "u8.CopyTo(wav.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), (short) channels);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), sampleRate);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), byteRate);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), blockAlign);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), bitsPerSample);

        "data"u8.CopyTo(wav.AsSpan(36));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), pcm.Length);
        pcm.CopyTo(wav, 44);

        return wav;
    }
}

public sealed class PcmTrack
{
    public byte[] Pcm { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public float Duration { get; }

    public PcmTrack(byte[] pcm, int sampleRate, int channels)
    {
        Pcm = pcm;
        SampleRate = sampleRate;
        Channels = channels;
        Duration = sampleRate > 0 && channels > 0 ? pcm.Length / (float) (sampleRate * channels * 2) : 0f;
    }
}
