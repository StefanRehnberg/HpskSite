using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace HpskSite.Services.Chat
{
    public sealed record ChatImageProcessed(byte[] Main, byte[] Thumb, string ContentType, int Width, int Height, byte[] Hash);

    /// <summary>
    /// Avkodar, kontrollerar och skriver om en chattbild (1b-3). Allt klienten skickar misstros: formatet avgörs av innehållet (JPEG, PNG, WebP, aldrig GIF), pixeltaket
    /// prövas på huvudet innan bilden avkodas i minnet, orienteringen bakas in i pixlarna innan metadatan nollas (EXIF/GPS, ICC, IPTC, XMP och PNG-textblock bort),
    /// längsta sidan klipps till 1600 px, och en liten förhandsbild (640 px) görs direkt så att den inte behöver avkodas igen för varje visning. Bara EN bild avkodas åt
    /// gången i en instans (egen grind, skild från sajtens övriga bildflöden så att en klubbkväll inte köar nyhetsbilderna), med tidsgräns. Ren avkodning via
    /// <see cref="HpskSite.Services.Media.SafeImageConfiguration"/> (TIFF avstängd).
    /// </summary>
    public static class ChatImageProcessor
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);   // processlås med flit: skyddar minnet (win-x86), aldrig data
        private static readonly TimeSpan GateWait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(10);

        public static async Task<(ChatImageProcessed? Image, ChatImageFailure Failure)> ProcessAsync(Stream input, string? fileName, long length, CancellationToken ct = default)
        {
            if (length <= 0) return (null, ChatImageFailure.Empty);
            if (length > ChatImageRules.MaxUploadBytes) return (null, ChatImageFailure.TooLarge);
            if (!ChatImageRules.IsAllowedExtension(fileName)) return (null, ChatImageFailure.BadFormat);
            if (!await Gate.WaitAsync(GateWait, ct)) return (null, ChatImageFailure.Busy);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(DecodeTimeout);
                return await CoreAsync(input, cts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, ChatImageFailure.Busy); }
            finally { Gate.Release(); }
        }

        private static async Task<(ChatImageProcessed? Image, ChatImageFailure Failure)> CoreAsync(Stream input, CancellationToken ct)
        {
            try
            {
                var options = new DecoderOptions { Configuration = HpskSite.Services.Media.SafeImageConfiguration.Instance, MaxFrames = 1 };
                var info = await Image.IdentifyAsync(options, input, ct);
                if (info == null) return (null, ChatImageFailure.NotAnImage);
                var type = ChatImageRules.ContentTypeForFormat(info.Metadata.DecodedImageFormat?.Name);
                if (type == null) return (null, ChatImageFailure.BadFormat);
                if ((long)info.Width * info.Height > ChatImageRules.MaxPixels) return (null, ChatImageFailure.TooManyPixels);
                input.Position = 0;
                using var image = await Image.LoadAsync(options, input, ct);

                // Orienteringen ska tas ur EXIF och bakas in i pixlarna INNAN metadatan nollas, annars ligger en stående mobilbild på sidan.
                image.Mutate(c => c.AutoOrient());
                Strip(image);
                if (Math.Max(image.Width, image.Height) > ChatImageRules.MaxSide)
                {
                    var f = (double)ChatImageRules.MaxSide / Math.Max(image.Width, image.Height);
                    image.Mutate(c => c.Resize(Math.Max(1, (int)Math.Round(image.Width * f)), Math.Max(1, (int)Math.Round(image.Height * f))));
                }
                var main = await EncodeAsync(image, type, ct);
                byte[] thumb;
                if (image.Width <= ChatImageRules.ThumbWidth) thumb = main;
                else
                {
                    using var small = image.Clone(c => c.Resize(ChatImageRules.ThumbWidth, 0));
                    thumb = await EncodeAsync(small, type, ct);
                }
                return (new ChatImageProcessed(main, thumb, type, image.Width, image.Height, SHA256.HashData(main)), ChatImageFailure.None);
            }
            catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or NotSupportedException or InvalidOperationException or ImageProcessingException)
            {
                return (null, ChatImageFailure.NotAnImage);
            }
        }

        private static void Strip(Image image)
        {
            image.Metadata.ExifProfile = null;
            image.Metadata.IccProfile = null;
            image.Metadata.IptcProfile = null;
            image.Metadata.XmpProfile = null;
            image.Metadata.CicpProfile = null;
            // PNG bär text i egna block (Author, Comment, Software …): de släpps inte vidare.
            if (image.Metadata.TryGetPngMetadata(out var png)) png.TextData.Clear();
        }

        private static async Task<byte[]> EncodeAsync(Image image, string contentType, CancellationToken ct)
        {
            SixLabors.ImageSharp.Formats.IImageEncoder encoder = contentType switch
            {
                "image/png" => new PngEncoder(),
                "image/webp" => new WebpEncoder { Quality = 85 },
                _ => new JpegEncoder { Quality = 85 },
            };
            using var ms = new MemoryStream();
            await image.SaveAsync(ms, encoder, ct);
            return ms.ToArray();
        }
    }
}
