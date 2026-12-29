using ILGPU.Runtime;
using SpawnDev.Codecs;
using SpawnDev.Codecs.Images;
using SpawnDev.Codecs.Images.Jpeg;
using SpawnDev.Codecs.Images.WebP;
using SpawnDev.ILGPU.ML.Preprocessing;

namespace BrainSpawn.Brain;

/// <summary>Reads JPEG and WebP files for models that are shown pictures. The library reads PNG itself and leaves these to its host, because a browser needs nothing for them.</summary>
sealed class PhotoReader : IDisposable
{
    readonly SemaphoreSlim _one = new(1); // a decoder takes one file at a time
    readonly Accelerator _accelerator;
    readonly Func<byte[], Task<DecodedPicture?>> _read;
    JpegDecoderGpu? _jpeg;
    WebPDecoderGpu? _webp;

    public PhotoReader(Accelerator accelerator)
    {
        _accelerator = accelerator;
        PictureDecoder.Other = _read = ReadAsync;
    }

    /// <summary>Null for other files and damaged ones.</summary>
    async Task<DecodedPicture?> ReadAsync(byte[] file)
    {
        var format = PictureDecoder.FormatOf(file);
        if (format is not ("JPEG" or "WebP")) return null;
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            // A phone notes how it was held. Not turned upright, the model would see the photo lying on its side.
            var picture = format == "JPEG" ? await (_jpeg ??= new(_accelerator)).DecodeAsync(file, PixelFormat.Rgba8, new JpegDecodeOptions { ApplyOrientation = true }).ConfigureAwait(false)
                : await (_webp ??= new(_accelerator)).DecodeAsync(file, PixelFormat.Rgba8).ConfigureAwait(false);
            return new(picture.Info.Width, picture.Info.Height, picture.Pixels);
        }
        catch (ImageDecodeException) { return null; }
        catch (DecodeLimitException ex) { throw new NotSupportedException(ex.Message, ex); }
        finally { _one.Release(); }
    }

    public void Dispose()
    {
        if (PictureDecoder.Other == _read) PictureDecoder.Other = null; // the next engine may have begun already
        _jpeg?.Dispose();
        _webp?.Dispose();
    }
}
