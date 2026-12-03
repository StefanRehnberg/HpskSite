using System.Reflection;
using System.Runtime.CompilerServices;
using HpskSite.Services.Storage;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Chattbildernas lagringsområde (1b-3). Området MÅSTE stå på tre ställen: konstanten i <see cref="FileStoreAreas"/> (privat, aldrig i <c>PublicAreas</c>),
    /// raden i <c>FileStorageMigrationService.Areas</c> (en explicit lista: glöms området flyttas aldrig bilderna vid blobbytet och blir osynliga), och serveringen
    /// genom en grindad controller. Det här är spärren för de två första.
    /// </summary>
    public class ChatImageAreaTests
    {
        private static string MigrationSource([CallerFilePath] string thisFile = "") =>
            File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "HpskSite", "Services", "Storage", "FileStorageMigrationService.cs")));

        [Fact]
        public void Chattbilderna_ar_ett_privat_omrade_aldrig_publikt()
        {
            Assert.Equal("club-chat-images", FileStoreAreas.ClubChatImages);
            Assert.False(FileStoreAreas.IsPublic(FileStoreAreas.ClubChatImages));
            Assert.DoesNotContain(FileStoreAreas.ClubChatImages, FileStoreAreas.PublicAreas);
            Assert.True(FileStoreNames.IsValidArea(FileStoreAreas.ClubChatImages));
        }

        [Fact]
        public void Varje_privat_omrade_ar_med_i_blobbflyttens_lista()
        {
            // Alla konstanter i FileStoreAreas som inte är publika ska stå i migreringens Areas. Dokumentarkivet är konfigurerbart och står där som _documents.StoragePath.
            var src = MigrationSource();
            var privateAreas = typeof(FileStoreAreas).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (Name: f.Name, Value: (string)f.GetRawConstantValue()!))
                .Where(a => !FileStoreAreas.IsPublic(a.Value))
                .ToList();
            Assert.NotEmpty(privateAreas);
            var missing = privateAreas.Where(a => !src.Contains("FileStoreAreas." + a.Name)).Select(a => a.Name).ToList();
            Assert.True(missing.Count == 0, "Privata områden som saknas i FileStorageMigrationService.Areas (bilderna flyttas då inte vid blobbytet): " + string.Join(", ", missing));
        }
    }
}
