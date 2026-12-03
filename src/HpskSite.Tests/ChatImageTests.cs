using System.Text;
using HpskSite.Services.Chat;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Png.Chunks;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Klubbchattens bildregler (1b-3) och bildbehandlingen med riktiga bilder: format, tak, orientering, metadata.</summary>
    public class ChatImageTests
    {
        // ── Regler ──

        [Theory]
        [InlineData("a.jpg", true)] [InlineData("A.JPEG", true)] [InlineData("x.png", true)] [InlineData("x.webp", true)]
        [InlineData("x.gif", false)] [InlineData("x.svg", false)] [InlineData("x.heic", false)] [InlineData("x.jpg.exe", false)] [InlineData("x", false)] [InlineData(null, false)]
        public void Bara_jpeg_png_och_webp_andelser(string? name, bool ok) => Assert.Equal(ok, ChatImageRules.IsAllowedExtension(name));

        [Theory]
        [InlineData("JPEG", "image/jpeg")] [InlineData("PNG", "image/png")] [InlineData("WebP", "image/webp")]
        [InlineData("GIF", null)] [InlineData("BMP", null)] [InlineData("TIFF", null)] [InlineData(null, null)]
        public void Formatet_avgors_av_innehallet_och_gif_ar_inte_tillaten(string? format, string? expected)
            => Assert.Equal(expected, ChatImageRules.ContentTypeForFormat(format));

        [Fact]
        public void Kvoten_ar_klubbens_eget_varde_annars_forvalet_och_noll_stanger()
        {
            Assert.Equal(100L * 1024 * 1024, ChatImageRules.QuotaBytes(null, 100));
            Assert.Equal(300L * 1024 * 1024, ChatImageRules.QuotaBytes(300, 100));
            Assert.Equal(0, ChatImageRules.QuotaBytes(0, 100));
            Assert.Equal(0, ChatImageRules.QuotaBytes(-5, 100));
        }

        [Fact]
        public void Kvoten_slappar_in_precis_upp_till_gransen()
        {
            Assert.True(ChatImageRules.QuotaAllows(90, 10, 100));
            Assert.False(ChatImageRules.QuotaAllows(90, 11, 100));
            Assert.False(ChatImageRules.QuotaAllows(0, 1, 0));
        }

        [Fact]
        public void Lagringsnamnen_ar_slumpade_hex_och_miniatyren_har_sitt_eget()
        {
            var n = ChatImageRules.NewStoredName();
            Assert.True(ChatImageRules.IsValidStoredName(n));
            Assert.NotEqual(n, ChatImageRules.NewStoredName());
            Assert.Equal(n + ".jpg", ChatImageRules.StoredFile(n, "image/jpeg"));
            Assert.Equal(n + "_s.webp", ChatImageRules.StoredFile(n, "image/webp", thumb: true));
            Assert.False(ChatImageRules.IsValidStoredName("../etc/passwd"));
            Assert.False(ChatImageRules.IsValidStoredName(n.ToUpperInvariant()));
            Assert.False(ChatImageRules.IsValidStoredName(n[..31]));
        }

        [Theory]
        // läsrätt, skickad, uppladdaren, borttaget/dolt, efter golvet → får se
        [InlineData(true, true, false, false, true, true)]
        [InlineData(false, true, false, false, true, false)]    // ingen läsrätt: aldrig (orakelordningen)
        [InlineData(false, false, true, false, true, false)]    // inte ens uppladdaren utan läsrätt
        [InlineData(true, true, false, true, true, false)]      // borttaget eller dolt meddelande
        [InlineData(true, true, false, false, false, false)]    // före betraktarens historikgolv
        [InlineData(true, false, true, false, true, true)]      // ej skickad: bara uppladdaren
        [InlineData(true, false, false, false, true, false)]    // ej skickad: ingen annan
        public void Vem_som_far_se_en_bild(bool canRead, bool attached, bool uploader, bool gone, bool afterFloor, bool expected)
            => Assert.Equal(expected, ChatImageRules.CanView(canRead, attached, uploader, gone, afterFloor));

        [Fact]
        public void Varje_felorsak_har_en_egen_text_och_kvotens_text_sager_vem_som_kan_gora_nagot()
        {
            var texts = Enum.GetValues<ChatImageFailure>().Where(f => f != ChatImageFailure.None).Select(ChatImageRules.Message).ToList();
            Assert.Equal(texts.Count, texts.Distinct().Count());
            Assert.Contains("pistol.nu", ChatImageRules.Message(ChatImageFailure.QuotaFull));
            Assert.Contains("GIF", ChatImageRules.Message(ChatImageFailure.BadFormat));
        }

        // ── Bildbehandling ──

        private static byte[] Make(int w, int h, Action<Image<Rgba32>>? prepare = null, string format = "jpeg")
        {
            using var img = new Image<Rgba32>(w, h, new Rgba32(200, 30, 30, 255));
            prepare?.Invoke(img);
            using var ms = new MemoryStream();
            switch (format)
            {
                case "png": img.Save(ms, new PngEncoder()); break;
                case "webp": img.Save(ms, new WebpEncoder()); break;
                case "gif": img.Save(ms, new GifEncoder()); break;
                default: img.Save(ms, new JpegEncoder()); break;
            }
            return ms.ToArray();
        }

        private static Task<(ChatImageProcessed? Image, ChatImageFailure Failure)> Run(byte[] bytes, string name)
            => ChatImageProcessor.ProcessAsync(new MemoryStream(bytes), name, bytes.Length);

        [Theory]
        [InlineData("jpeg", "a.jpg", "image/jpeg")] [InlineData("png", "a.png", "image/png")] [InlineData("webp", "a.webp", "image/webp")]
        public async Task De_tre_formaten_tas_emot_och_behaller_sin_typ(string format, string name, string type)
        {
            var (img, f) = await Run(Make(800, 600, null, format), name);
            Assert.Equal(ChatImageFailure.None, f);
            Assert.Equal(type, img!.ContentType);
            Assert.Equal((800, 600), (img.Width, img.Height));
            Assert.Equal(32, img.Hash.Length);
        }

        [Fact]
        public async Task En_stor_bild_klipps_till_1600_langsta_sida_och_far_en_miniatyr_pa_640()
        {
            var (img, f) = await Run(Make(3000, 2000), "stor.jpg");
            Assert.Equal(ChatImageFailure.None, f);
            Assert.Equal((1600, 1067), (img!.Width, img.Height));
            using var thumb = Image.Load(img.Thumb);
            Assert.Equal(640, thumb.Width);
            Assert.True(img.Thumb.Length < img.Main.Length);
        }

        [Fact]
        public async Task En_liten_bild_forstoras_aldrig_och_miniatyren_ar_da_samma_bild()
        {
            var (img, _) = await Run(Make(300, 200), "liten.jpg");
            Assert.Equal((300, 200), (img!.Width, img.Height));
            Assert.Same(img.Main, img.Thumb);
        }

        [Fact]
        public async Task Exif_och_gps_tas_bort_men_orienteringen_bakas_in()
        {
            var bytes = Make(100, 50, i =>
            {
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.Make, "TestTelefon");
                exif.SetValue(ExifTag.GPSLatitudeRef, "N");
                exif.SetValue(ExifTag.Orientation, (ushort)6);   // 90 grader: 100x50 ska bli 50x100
                i.Metadata.ExifProfile = exif;
            });
            Assert.Contains("TestTelefon", Encoding.Latin1.GetString(bytes));   // provet är giltigt: metadatan finns i originalet
            var (img, f) = await Run(bytes, "kamera.jpg");
            Assert.Equal(ChatImageFailure.None, f);
            Assert.Equal((50, 100), (img!.Width, img.Height));
            Assert.DoesNotContain("TestTelefon", Encoding.Latin1.GetString(img.Main));
            Assert.DoesNotContain("Exif", Encoding.Latin1.GetString(img.Main));
            using var back = Image.Load(img.Main);
            Assert.Null(back.Metadata.ExifProfile);
        }

        [Fact]
        public async Task Png_textblock_tas_bort()
        {
            var bytes = Make(50, 50, i => i.Metadata.GetPngMetadata().TextData.Add(new PngTextData("Author", "Hemlig Person", "", "")), "png");
            Assert.Contains("Hemlig Person", Encoding.Latin1.GetString(bytes));
            var (img, f) = await Run(bytes, "a.png");
            Assert.Equal(ChatImageFailure.None, f);
            Assert.DoesNotContain("Hemlig Person", Encoding.Latin1.GetString(img!.Main));
        }

        [Fact]
        public async Task Gif_nekas_oavsett_andelse()
        {
            var gif = Make(50, 50, null, "gif");
            Assert.Equal(ChatImageFailure.BadFormat, (await Run(gif, "a.gif")).Failure);       // ändelsen
            Assert.Equal(ChatImageFailure.BadFormat, (await Run(gif, "a.jpg")).Failure);       // gif med jpg-ändelse: innehållet avgör
        }

        [Fact]
        public async Task Html_och_svg_som_bild_nekas()
        {
            Assert.Equal(ChatImageFailure.NotAnImage, (await Run(Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"), "x.jpg")).Failure);
            Assert.Equal(ChatImageFailure.NotAnImage, (await Run(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"), "x.png")).Failure);
            Assert.Equal(ChatImageFailure.NotAnImage, (await Run(new byte[] { 1, 2, 3, 4, 5 }, "x.webp")).Failure);
        }

        [Fact]
        public async Task Tom_fil_for_stor_fil_och_fel_andelse_nekas_innan_avkodning()
        {
            Assert.Equal(ChatImageFailure.Empty, (await Run(Array.Empty<byte>(), "a.jpg")).Failure);
            Assert.Equal(ChatImageFailure.TooLarge, (await ChatImageProcessor.ProcessAsync(new MemoryStream(Make(10, 10)), "a.jpg", ChatImageRules.MaxUploadBytes + 1)).Failure);
            Assert.Equal(ChatImageFailure.BadFormat, (await Run(Make(10, 10), "a.exe")).Failure);
        }

        [Fact]
        public async Task Pixeltaket_prövas_pa_huvudet_innan_bilden_avkodas()
        {
            // 6000x5000 = 30 Mpx, en enfärgad png blir bara några kB men skulle ta ~120 MB avkodad.
            var bytes = Make(6000, 5000, null, "png");
            Assert.True(bytes.Length < ChatImageRules.MaxUploadBytes);
            Assert.Equal(ChatImageFailure.TooManyPixels, (await Run(bytes, "bomb.png")).Failure);
        }

        [Fact]
        public async Task Ett_rimligt_stort_foto_pa_24_megapixel_gar_igenom()
        {
            var (img, f) = await Run(Make(6000, 4000, null, "png"), "foto.png");
            Assert.Equal(ChatImageFailure.None, f);
            Assert.Equal((1600, 1067), (img!.Width, img.Height));
        }
    }
}
