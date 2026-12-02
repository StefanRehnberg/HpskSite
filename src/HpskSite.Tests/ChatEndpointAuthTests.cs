using System.Reflection;
using System.Runtime.CompilerServices;
using HpskSite.Controllers;
using HpskSite.Services.Security;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klubbchattens endpoints (etapp 1a). De generella baslinjetesterna ser att en action ÄR märkt, inte att den prövar rätt sak:
    /// här fäller bygget för (1) en omärkt chattaction, (2) en skrivande action utan antiforgery-skydd och
    /// (3) en sajtadmin-action som inte går genom <c>SiteAdminAsync()</c> (som kräver inloggning OCH sajtadmin).
    /// </summary>
    public class ChatEndpointAuthTests
    {
        private static readonly string[] AdminActions =
            { "AdminState", "RunSweepNow", "SetMode", "SetPilot", "AdminReview", "AdminHandle" };

        private static IEnumerable<MethodInfo> Actions(Type t) =>
            t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => typeof(IActionResult).IsAssignableFrom(m.ReturnType)
                            || (m.ReturnType.IsGenericType && typeof(IActionResult).IsAssignableFrom(m.ReturnType.GetGenericArguments()[0])));

        [Theory]
        [InlineData(typeof(ClubChatController))]
        [InlineData(typeof(KlubbchattController))]
        public void Varje_chattaction_ar_markt(Type controller)
        {
            var unmarked = Actions(controller).Where(m => EndpointAuthClassifier.Classify(m) == EndpointAuthKind.Unclassified)
                .Select(m => m.Name).ToList();
            Assert.True(unmarked.Count == 0, "Omärkta chattactions: " + string.Join(", ", unmarked));
            Assert.NotEmpty(Actions(controller));
        }

        [Fact]
        public void Varje_skrivande_chattaction_har_antiforgery()
        {
            var missing = Actions(typeof(ClubChatController))
                .Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null && m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() == null)
                .Select(m => m.Name).ToList();
            Assert.True(missing.Count == 0, "POST utan [ValidateAntiForgeryToken]: " + string.Join(", ", missing));
        }

        [Fact]
        public void Ingen_chattaction_som_andrar_nagot_ar_en_GET()
        {
            // Läsande: State, Messages, Reports, Reach, AdminState. Allt annat ska vara POST.
            var reads = new HashSet<string> { "State", "Messages", "Reports", "Reach", "AdminState", "Index" };
            var bad = Actions(typeof(ClubChatController))
                .Where(m => !reads.Contains(m.Name) && m.GetCustomAttribute<HttpPostAttribute>() == null)
                .Select(m => m.Name).ToList();
            Assert.True(bad.Count == 0, "Skrivande action som inte är POST: " + string.Join(", ", bad));
        }

        [Fact]
        public void Sajtadmin_actions_gar_genom_SiteAdminAsync()
        {
            var src = File.ReadAllText(ControllerPath());
            foreach (var name in AdminActions)
            {
                var start = src.IndexOf($"Task<IActionResult> {name}(", StringComparison.Ordinal);
                Assert.True(start > 0, $"{name} hittades inte i ClubChatController.cs");
                var next = src.IndexOf("[HttpPost]", start + 10, StringComparison.Ordinal);
                var nextGet = src.IndexOf("[HttpGet]", start + 10, StringComparison.Ordinal);
                var ends = new[] { next, nextGet }.Where(i => i > 0).DefaultIfEmpty(src.Length).Min();
                var body = src.Substring(start, ends - start);
                Assert.True(body.Contains("SiteAdminAsync()", StringComparison.Ordinal), $"{name} prövar inte sajtadmin via SiteAdminAsync()");
            }
        }

        [Fact]
        public void Sajtadmin_kontrollen_kraver_inloggning_och_admin()
        {
            var src = File.ReadAllText(ControllerPath());
            var start = src.IndexOf("SiteAdminAsync()", StringComparison.Ordinal);
            // Hitta definitionen (inte första anropet)
            var def = src.IndexOf("> SiteAdminAsync()", StringComparison.Ordinal);
            Assert.True(def > 0);
            var body = src.Substring(def, Math.Min(900, src.Length - def));
            Assert.Contains("IsCurrentUserAdminAsync", body);
            Assert.Contains("denied", body);
        }

        private static string ControllerPath([CallerFilePath] string thisFile = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "HpskSite", "Controllers", "ClubChatController.cs"));
    }
}
