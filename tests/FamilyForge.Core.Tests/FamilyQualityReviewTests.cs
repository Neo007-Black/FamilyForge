using System;
using System.IO;
using FamilyForge.Core.Settings;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class FamilyQualityReviewTests
    {
        [Fact]
        public void DoorCannotBeApprovedWhenARequiredTypeWasNotTested()
        {
            var checks = new JArray(
                Check("Small", "Wall placement", "passed"),
                Check("Small", "Wall opening", "passed"),
                Check("Small", "Nominal opening area", "passed"));
            Assert.Empty(FamilyQualityReview.Evaluate("OST_Doors", "2024", true, new[] { "Small" }, null, checks).Blockers);

            var missing = FamilyQualityReview.Evaluate("Doors", "2024", true, new[] { "Small", "Large" }, null, checks);
            Assert.Contains(missing.Blockers, message => message.Contains("Every declared type"));
        }

        [Fact]
        public void FailedMeasurementsBlockApprovalAndUnsupportedRowsStayVisible()
        {
            var flex = new JArray(Check("Small", "Panel", "failed", "Native bounds differ"),
                Check("Small", "Sweep", "unsupported", "Profile was unmeasured"));
            var result = FamilyQualityReview.Evaluate("Generic Models", "2024", true, new[] { "Small" }, flex, null);
            Assert.Contains(result.Blockers, message => message.Contains("Native bounds differ"));
            Assert.Contains(result.Unverified, message => message.Contains("Profile was unmeasured"));
        }

        [Fact]
        public void ApprovalBelongsToTheExactSavedArtifact()
        {
            var root = Path.Combine(Path.GetTempPath(), "ff-quality-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new HistoryStore(root);
                var rfa = Path.Combine(root, "test.rfa");
                File.WriteAllText(rfa, "original");
                var entry = store.Save(new HistoryEntry
                {
                    Name = "Test family", Spec = new FamilySpec(), RfaPath = rfa,
                    RfaFingerprint = FamilyQualityReview.Fingerprint(rfa), QualityReview = new FamilyQualityReview()
                });

                Assert.Null(store.Get(entry.Id).ApprovedAt);
                Assert.Throws<InvalidOperationException>(() => store.Approve(entry.Id, "stale review"));
                Assert.NotNull(store.Approve(entry.Id, entry.RfaFingerprint).ApprovedAt);
                Assert.NotNull(store.Get(entry.Id).ApprovedAt);

                File.WriteAllText(rfa, "replaced");
                Assert.False(FamilyQualityReview.MatchesFile(store.Get(entry.Id)));
                Assert.Throws<InvalidOperationException>(() => store.Approve(entry.Id, entry.RfaFingerprint));
            }
            finally { Directory.Delete(root, true); }
        }

        private static JObject Check(string type, string part, string status, string message = null) => new JObject
        {
            ["type"] = type, ["part"] = part, ["status"] = status, ["message"] = message
        };
    }
}
